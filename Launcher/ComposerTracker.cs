using System.Runtime.InteropServices;
using System.Text;

namespace AemeathLauncher;

/// <summary>
/// 基于原生 Windows COM UIA3（CUIAutomation8 / CUIAutomation）的对话框实时追踪器。
/// 在独立 MTA 后台线程中运行，负责唤醒 Chromium/Electron 无障碍树、定位聊天输入框卡片、
/// 并以约 30 FPS 频率读取缓存节点的最新 BoundingRectangle，实现文本框增高/变矮与侧边栏开关时的实时贴合。
/// </summary>
internal sealed class ComposerTracker : IDisposable
{
    public readonly struct Snapshot
    {
        public bool HasBounds { get; init; }
        public double Left { get; init; }
        public double Right { get; init; }
        public double Top { get; init; }
        public double Bottom { get; init; }
        public string DebugLine { get; init; }
    }

    private readonly object _stateLock = new();
    private readonly ManualResetEventSlim _wakeSignal = new(false);
    private readonly Thread _workerThread;
    private volatile bool _disposed;

    // 主线程写入的最新窗口几何信息
    private IntPtr _targetHwnd;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private double _winLeft;
    private double _winTop;
    private double _winRight;
    private double _winBottom;
    private bool _trackingActive;

    // 后台线程发布的最新对话框轨道快照
    private Snapshot _latest = new() { HasBounds = false, DebugLine = "init" };
    private long _lastValidBoundsMs;

    // 仅在 MTA 工作线程内部访问的状态
    private readonly Dictionary<IntPtr, long> _lastWakeMsByHwnd = new();
    private IUIAutomation? _uia;
    private IUIAutomationTreeWalker? _rawWalker;
    private IUIAutomationCondition? _editOrTextboxCond;
    private IUIAutomationCondition? _docCond;
    private IUIAutomationCondition? _groupCond;

    private IntPtr _cachedHwnd;
    private IUIAutomationElement? _cachedEdit;
    private IUIAutomationElement? _cachedCard;
    private long _lastFullScanMs;
    private long _lastFocusCheckMs;

    // UIA3 常量（来自 Windows SDK UIAutomationClient.h）
    private const int UIA_ControlTypePropertyId = 30003;
    private const int UIA_AriaRolePropertyId = 30101;
    private const int UIA_EditControlTypeId = 50004;
    private const int UIA_GroupControlTypeId = 50026;
    private const int UIA_DocumentControlTypeId = 50030;
    private const int TreeScope_Descendants = 4;

    private static readonly Guid ClsidCUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");
    private static readonly Guid ClsidCUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");
    private static readonly Guid IidIAccessible = new("618736e0-3c3d-11cf-810c-00aa00389b71");

    public ComposerTracker()
    {
        _workerThread = new Thread(WorkerLoop)
        {
            Name = "AemeathComposerUia3Tracker",
            IsBackground = true
        };
        _workerThread.SetApartmentState(ApartmentState.MTA);
        _workerThread.Start();
    }

    public void UpdateTargetWindow(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        bool active)
    {
        bool hwndChanged;
        lock (_stateLock)
        {
            hwndChanged = hwnd != _targetHwnd;
            _targetHwnd = hwnd;
            _scaleX = scaleX > 0 ? scaleX : 1.0;
            _scaleY = scaleY > 0 ? scaleY : 1.0;
            _winLeft = winLeft;
            _winTop = winTop;
            _winRight = winRight;
            _winBottom = winBottom;
            _trackingActive = active;
        }

        if (hwndChanged || active)
        {
            _wakeSignal.Set();
        }
    }

    public Snapshot GetLatestSnapshot()
    {
        lock (_stateLock)
        {
            return _latest;
        }
    }

    private void Publish(bool hasBounds, double left, double right, double top, double bottom, string debugLine)
    {
        long nowMs = Environment.TickCount64;
        lock (_stateLock)
        {
            if (hasBounds)
            {
                _lastValidBoundsMs = nowMs;
                _latest = new Snapshot
                {
                    HasBounds = true,
                    Left = left,
                    Right = right,
                    Top = top,
                    Bottom = bottom,
                    DebugLine = debugLine
                };
            }
            else
            {
                // 失联 700ms 内保留上一次有效坐标，防止发送消息或 React 瞬间重绘造成小爱闪跳
                bool keepStale = _latest.HasBounds && (nowMs - _lastValidBoundsMs) < 700;
                _latest = new Snapshot
                {
                    HasBounds = keepStale,
                    Left = keepStale ? _latest.Left : 0,
                    Right = keepStale ? _latest.Right : 0,
                    Top = keepStale ? _latest.Top : 0,
                    Bottom = keepStale ? _latest.Bottom : 0,
                    DebugLine = debugLine
                };
            }
        }
    }

    private void WorkerLoop()
    {
        try
        {
            InitUia3();
        }
        catch (Exception ex)
        {
            Publish(false, 0, 0, 0, 0, $"uia3-init-err:{ex.GetType().Name}");
            return;
        }

        while (!_disposed)
        {
            IntPtr hwnd;
            double scaleX, scaleY, winLeft, winTop, winRight, winBottom;
            bool active;

            lock (_stateLock)
            {
                hwnd = _targetHwnd;
                scaleX = _scaleX;
                scaleY = _scaleY;
                winLeft = _winLeft;
                winTop = _winTop;
                winRight = _winRight;
                winBottom = _winBottom;
                active = _trackingActive;
            }

            if (!active || hwnd == IntPtr.Zero)
            {
                _wakeSignal.Wait(180);
                _wakeSignal.Reset();
                continue;
            }

            try
            {
                PollOnce(hwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom);
            }
            catch (Exception ex)
            {
                ClearCache();
                Publish(false, 0, 0, 0, 0, $"uia3-poll-err:{ex.GetType().Name}");
            }

            // 命中缓存时 33ms (~30 FPS) 实时跟踪文本框高度与侧边栏平移；未命中时 180ms 轻量重试
            int waitMs = _cachedEdit is not null ? 33 : 180;
            _wakeSignal.Wait(waitMs);
            _wakeSignal.Reset();
        }

        ClearCache();
        SafeRelease(ref _groupCond);
        SafeRelease(ref _docCond);
        SafeRelease(ref _editOrTextboxCond);
        SafeRelease(ref _rawWalker);
        SafeRelease(ref _uia);
    }

    private void InitUia3()
    {
        object? comObj = null;
        try
        {
            Type? t8 = Type.GetTypeFromCLSID(ClsidCUIAutomation8);
            if (t8 is not null)
            {
                comObj = Activator.CreateInstance(t8);
            }
        }
        catch
        {
            // 回退到 CUIAutomation
        }

        if (comObj is null)
        {
            Type? t = Type.GetTypeFromCLSID(ClsidCUIAutomation);
            if (t is not null)
            {
                comObj = Activator.CreateInstance(t);
            }
        }

        _uia = comObj as IUIAutomation ?? throw new InvalidOperationException("Unable to create IUIAutomation COM instance.");
        _rawWalker = _uia.RawViewWalker;

        IUIAutomationCondition? editCond = _uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_EditControlTypeId);
        IUIAutomationCondition? roleTextboxCond = _uia.CreatePropertyCondition(UIA_AriaRolePropertyId, "textbox");
        _editOrTextboxCond = _uia.CreateOrCondition(editCond, roleTextboxCond);
        SafeRelease(ref editCond);
        SafeRelease(ref roleTextboxCond);

        _docCond = _uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_DocumentControlTypeId);
        _groupCond = _uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_GroupControlTypeId);
    }

    private void PollOnce(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom)
    {
        if (_uia is null || _rawWalker is null) return;

        double winW = winRight - winLeft;
        double winH = winBottom - winTop;
        if (winW < 260 || winH < 200)
        {
            Publish(false, 0, 0, 0, 0, $"win-too-small:{winW:F0}x{winH:F0}");
            return;
        }

        if (hwnd != _cachedHwnd)
        {
            ClearCache();
            _cachedHwnd = hwnd;
        }

        long nowMs = Environment.TickCount64;

        // 1. 快路径：直接读取已锁定输入框及外层卡片的实时坐标（< 0.5ms，约 30 FPS）
        if (_cachedEdit is not null)
        {
            if (TryReadCachedComposerBounds(
                scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                out double rLeft, out double rRight, out double rTop, out double rBottom, out string fastDebug))
            {
                Publish(true, rLeft, rRight, rTop, rBottom, fastDebug);

                // 每 2.5 秒顺手用焦点检查是否切换到了另一个聊天输入框
                if (nowMs - _lastFocusCheckMs >= 2500)
                {
                    _lastFocusCheckMs = nowMs;
                    TryAdoptFocusedComposerIfDifferent(hwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom);
                }
                return;
            }

            // 缓存节点失效（例如发送消息后 DOM 重建或切换会话），立即清缓存重新探测
            ClearCache();
        }

        // 2. 唤醒 Chromium / Electron 无障碍树（节流，同一 HWND 最多每 3.5 秒唤醒一次）
        bool woke = MaybeWakeChromiumAccessibility(hwnd, nowMs);

        // 3. 优先检查当前键盘焦点元素（用户正在聊天框打字时零扫描秒中）
        if (TryDiscoverFromFocusedElement(
            hwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
            out IUIAutomationElement? focusEdit, out IUIAutomationElement? focusCard,
            out double fl, out double fr, out double ft, out double fb, out string focusDbg))
        {
            SetCache(hwnd, focusEdit!, focusCard);
            Publish(true, fl, fr, ft, fb, focusDbg);
            return;
        }

        // 4. 全树轻量扫描（节流避免高 CPU：未命中时最多每 450ms 扫一次）
        if (nowMs - _lastFullScanMs < 450)
        {
            return;
        }
        _lastFullScanMs = nowMs;

        if (TryDiscoverFromWindowTree(
            hwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom, woke,
            out IUIAutomationElement? foundEdit, out IUIAutomationElement? foundCard,
            out double tl, out double tr, out double tt, out double tb, out string treeDbg))
        {
            SetCache(hwnd, foundEdit!, foundCard);
            Publish(true, tl, tr, tt, tb, treeDbg);
        }
        else
        {
            Publish(false, 0, 0, 0, 0, treeDbg);
        }
    }

    private bool TryReadCachedComposerBounds(
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        out double railLeft,
        out double railRight,
        out double railTop,
        out double railBottom,
        out string debug)
    {
        railLeft = railRight = railTop = railBottom = 0;
        debug = string.Empty;

        if (_cachedEdit is null) return false;

        try
        {
            if (_cachedEdit.CurrentIsOffscreen != 0) return false;

            NativeMethods.RECT er = _cachedEdit.CurrentBoundingRectangle;
            if (!TryToLogicalRect(er, scaleX, scaleY, out double eL, out double eT, out double eR, out double eB))
            {
                return false;
            }

            double winW = winRight - winLeft;
            double winH = winBottom - winTop;
            double eW = eR - eL;
            double eH = eB - eT;

            if (eW < 140 || eW > winW * 0.96 || eH < 14 || eH > winH * 0.72) return false;
            if (eL < winLeft - 6 || eR > winRight + 6 || eT < winTop + 20 || eB > winBottom + 6) return false;

            double distToBottom = winBottom - eB;
            if (distToBottom < 2 || distToBottom > 280) return false;

            double cL = eL;
            double cT = eT - 12.0;
            double cR = eR;
            double cB = eB;
            bool usedCard = false;

            if (_cachedCard is not null)
            {
                try
                {
                    NativeMethods.RECT cr = _cachedCard.CurrentBoundingRectangle;
                    if (TryToLogicalRect(cr, scaleX, scaleY, out double pL, out double pT, out double pR, out double pB))
                    {
                        double pW = pR - pL;
                        double pH = pB - pT;
                        bool validCard =
                            pL >= winLeft + 2 &&
                            pR <= winRight - 2 &&
                            pW >= eW - 4 &&
                            pW <= Math.Min(winW * 0.95, eW + 280) &&
                            pT <= eT + 3 &&
                            (eT - pT) <= 56 &&
                            pB >= eB - 3 &&
                            (pB - eB) <= 110 &&
                            pH <= Math.Min(winH * 0.76, eH + 170);

                        if (validCard)
                        {
                            cL = pL;
                            cT = pT;
                            cR = pR;
                            cB = pB;
                            usedCard = true;
                        }
                        else
                        {
                            // 卡片关系发生变化，重新向上解析一次外层卡片
                            IUIAutomationElement? root = SafeElementFromHandle(_cachedHwnd);
                            IUIAutomationElement? newCard = FindComposerCardFromEdit(
                                _cachedEdit, root, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                                eL, eT, eR, eB, out double nl, out double nt, out double nr, out double nb, out _);
                            SafeRelease(ref root);

                            if (newCard is not null)
                            {
                                SafeRelease(ref _cachedCard);
                                _cachedCard = newCard;
                                cL = nl;
                                cT = nt;
                                cR = nr;
                                cB = nb;
                                usedCard = true;
                            }
                            else
                            {
                                SafeRelease(ref _cachedCard);
                            }
                        }
                    }
                    else
                    {
                        SafeRelease(ref _cachedCard);
                    }
                }
                catch
                {
                    SafeRelease(ref _cachedCard);
                }
            }

            railLeft = cL;
            railRight = cR;
            railTop = cT;
            railBottom = cB;
            debug = $"UIA3-Live({(usedCard ? "card" : "edit")}) edit=[{eL:F0},{eT:F0},{eR:F0},{eB:F0}] card=[{cL:F0},{cT:F0},{cR:F0},{cB:F0}]";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TryAdoptFocusedComposerIfDifferent(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom)
    {
        if (_uia is null || _cachedEdit is null) return;

        if (!TryDiscoverFromFocusedElement(
            hwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
            out IUIAutomationElement? fEdit, out IUIAutomationElement? fCard,
            out double l, out double r, out double t, out double b, out string dbg))
        {
            return;
        }

        try
        {
            bool same = _uia.CompareElements(_cachedEdit, fEdit!) != 0;
            if (same)
            {
                SafeRelease(ref fCard);
                SafeRelease(ref fEdit);
                return;
            }

            SetCache(hwnd, fEdit!, fCard);
            Publish(true, l, r, t, b, dbg);
        }
        catch
        {
            SafeRelease(ref fCard);
            SafeRelease(ref fEdit);
        }
    }

    private bool TryDiscoverFromFocusedElement(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        out IUIAutomationElement? editEl,
        out IUIAutomationElement? cardEl,
        out double railLeft,
        out double railRight,
        out double railTop,
        out double railBottom,
        out string debug)
    {
        editEl = null;
        cardEl = null;
        railLeft = railRight = railTop = railBottom = 0;
        debug = string.Empty;

        if (_uia is null || _rawWalker is null) return false;

        IUIAutomationElement? focused = null;
        IUIAutomationElement? cur = null;
        IUIAutomationElement? root = null;

        try
        {
            focused = _uia.GetFocusedElement();
            if (focused is null) return false;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint targetPid);
            int focusPid = focused.CurrentProcessId;
            if (targetPid != 0 && (uint)focusPid != targetPid)
            {
                // 也允许同进程组 Antigravity 渲染进程
                if (!AntigravityProcessManager.GetAntigravityProcessIds().Contains((uint)focusPid))
                {
                    return false;
                }
            }

            root = SafeElementFromHandle(hwnd);

            // Lexical/TipTap 有时焦点落在 contenteditable 内部的 Text/Paragraph 子节点上，向上看最多 3 层
            cur = focused;
            focused = null; // 交由 cur 负责释放
            for (int up = 0; up < 3 && cur is not null; up++)
            {
                if (TryScoreComposerCandidate(
                    cur, strictDocMode: false, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                    out double _, out double eL, out double eT, out double eR, out double eB, out string kind))
                {
                    IUIAutomationElement? card = FindComposerCardFromEdit(
                        cur, root, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                        eL, eT, eR, eB, out double cL, out double cT, out double cR, out double cB, out int depth);

                    editEl = cur;
                    cur = null; // 转移所有权给调用方
                    cardEl = card;
                    railLeft = cL;
                    railRight = cR;
                    railTop = cT;
                    railBottom = cB;
                    debug = $"UIA3-Focus({kind},d={depth}) edit=[{eL:F0},{eT:F0},{eR:F0},{eB:F0}] card=[{cL:F0},{cT:F0},{cR:F0},{cB:F0}]";
                    return true;
                }

                IUIAutomationElement? parent = SafeGetParent(cur);
                SafeRelease(ref cur);
                if (parent is null || (root is not null && SafeCompare(parent, root)))
                {
                    SafeRelease(ref parent);
                    break;
                }
                cur = parent;
            }
        }
        catch
        {
            // 忽略焦点瞬态异常
        }
        finally
        {
            SafeRelease(ref focused);
            SafeRelease(ref cur);
            SafeRelease(ref root);
        }

        return false;
    }

    private bool TryDiscoverFromWindowTree(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        bool wokeThisTick,
        out IUIAutomationElement? editEl,
        out IUIAutomationElement? cardEl,
        out double railLeft,
        out double railRight,
        out double railTop,
        out double railBottom,
        out string debug)
    {
        editEl = null;
        cardEl = null;
        railLeft = railRight = railTop = railBottom = 0;
        debug = "uia3-no-root";

        if (_uia is null || _editOrTextboxCond is null || _docCond is null || _groupCond is null)
        {
            return false;
        }

        IUIAutomationElement? root = SafeElementFromHandle(hwnd);
        if (root is null) return false;

        IUIAutomationElement? bestEdit = null;
        double bestScore = double.NegativeInfinity;
        double bestL = 0, bestT = 0, bestR = 0, bestB = 0;
        string bestKind = string.Empty;

        int editCount = 0;
        int docCount = 0;
        int groupCount = 0;

        void EvaluateArray(IUIAutomationElementArray? arr, bool strictDocMode)
        {
            if (arr is null) return;
            int len = arr.Length;
            for (int i = 0; i < len; i++)
            {
                IUIAutomationElement? node = null;
                try
                {
                    node = arr.GetElement(i);
                    if (node is null) continue;

                    if (TryScoreComposerCandidate(
                        node, strictDocMode, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                        out double score, out double l, out double t, out double r, out double b, out string kind))
                    {
                        if (score > bestScore)
                        {
                            SafeRelease(ref bestEdit);
                            bestEdit = node;
                            node = null; // 所有权转给 bestEdit
                            bestScore = score;
                            bestL = l;
                            bestT = t;
                            bestR = r;
                            bestB = b;
                            bestKind = kind;
                        }
                    }
                }
                catch
                {
                    // 跳过失效节点
                }
                finally
                {
                    SafeRelease(ref node);
                }
            }
        }

        try
        {
            IUIAutomationElementArray? edits = null;
            try
            {
                edits = root.FindAll(TreeScope_Descendants, _editOrTextboxCond);
                editCount = edits?.Length ?? 0;
                EvaluateArray(edits, strictDocMode: false);
            }
            finally
            {
                SafeRelease(ref edits);
            }

            if (bestEdit is null)
            {
                IUIAutomationElementArray? docs = null;
                try
                {
                    docs = root.FindAll(TreeScope_Descendants, _docCond);
                    docCount = docs?.Length ?? 0;
                    EvaluateArray(docs, strictDocMode: true);
                }
                finally
                {
                    SafeRelease(ref docs);
                }
            }

            if (bestEdit is null)
            {
                IUIAutomationElementArray? groups = null;
                try
                {
                    groups = root.FindAll(TreeScope_Descendants, _groupCond);
                    groupCount = groups?.Length ?? 0;
                    EvaluateArray(groups, strictDocMode: true);
                }
                finally
                {
                    SafeRelease(ref groups);
                }
            }

            if (bestEdit is null)
            {
                debug = $"uia3-not-found(edits={editCount},docs={docCount},groups={groupCount},wake={(wokeThisTick ? 1 : 0)})";
                return false;
            }

            IUIAutomationElement? card = FindComposerCardFromEdit(
                bestEdit, root, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                bestL, bestT, bestR, bestB, out double cL, out double cT, out double cR, out double cB, out int depth);

            editEl = bestEdit;
            bestEdit = null;
            cardEl = card;
            railLeft = cL;
            railRight = cR;
            railTop = cT;
            railBottom = cB;
            debug = $"UIA3-Scan({bestKind},edits={editCount},docs={docCount},d={depth}) edit=[{bestL:F0},{bestT:F0},{bestR:F0},{bestB:F0}] card=[{cL:F0},{cT:F0},{cR:F0},{cB:F0}]";
            return railRight - railLeft >= 150;
        }
        finally
        {
            SafeRelease(ref bestEdit);
            SafeRelease(ref root);
        }
    }

    private static bool TryScoreComposerCandidate(
        IUIAutomationElement node,
        bool strictDocMode,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        out double score,
        out double l,
        out double t,
        out double r,
        out double b,
        out string kind)
    {
        score = double.NegativeInfinity;
        l = t = r = b = 0;
        kind = string.Empty;

        if (node.CurrentIsOffscreen != 0 || node.CurrentIsEnabled == 0) return false;

        int ctrlType = node.CurrentControlType;
        string ariaRole = (SafeGetString(() => node.CurrentAriaRole) ?? string.Empty).Trim().ToLowerInvariant();
        bool isEditLike = ctrlType == UIA_EditControlTypeId || ariaRole == "textbox";
        bool isFocusable = node.CurrentIsKeyboardFocusable != 0;
        bool hasFocus = node.CurrentHasKeyboardFocus != 0;

        if (!isEditLike)
        {
            if (!strictDocMode) return false;
            if (!isFocusable && !hasFocus) return false;
            if (ctrlType != UIA_DocumentControlTypeId && ctrlType != UIA_GroupControlTypeId) return false;
        }

        NativeMethods.RECT rect = node.CurrentBoundingRectangle;
        if (!TryToLogicalRect(rect, scaleX, scaleY, out l, out t, out r, out b)) return false;

        double winW = winRight - winLeft;
        double winH = winBottom - winTop;
        double w = r - l;
        double h = b - t;

        if (l < winLeft - 6 || r > winRight + 6 || t < winTop + 24 || b > winBottom + 6) return false;
        if (w < 160 || w > winW * (strictDocMode ? 0.88 : 0.94)) return false;

        // 允许长多行输入框向上扩展（最高占窗口 65%），只要底边仍在窗口底部区域
        double maxH = strictDocMode ? Math.Min(320, winH * 0.45) : Math.Min(640, winH * 0.65);
        if (h < 16 || h > maxH) return false;

        double distToBottom = winBottom - b;
        if (distToBottom < 4 || distToBottom > 250) return false;

        string name = (SafeGetString(() => node.CurrentName) ?? string.Empty).ToLowerInvariant();
        string autoId = (SafeGetString(() => node.CurrentAutomationId) ?? string.Empty).ToLowerInvariant();
        string cls = (SafeGetString(() => node.CurrentClassName) ?? string.Empty).ToLowerInvariant();
        string meta = $"{name} {autoId} {cls}";

        if (meta.Contains("editor content") || meta.Contains("monaco") ||
            meta.Contains("xterm") || meta.Contains("terminal") ||
            meta.Contains("find") || meta.Contains("search") ||
            meta.Contains("replace") || meta.Contains("command palette") ||
            meta.Contains("quick input"))
        {
            return false;
        }

        bool hasChatKeyword =
            meta.Contains("ask") || meta.Contains("chat") || meta.Contains("message") ||
            meta.Contains("prompt") || meta.Contains("composer") || meta.Contains("anything") ||
            meta.Contains("input") || meta.Contains("对话") || meta.Contains("输入") ||
            meta.Contains("消息") || meta.Contains("发送");

        if (strictDocMode && !isEditLike && !hasChatKeyword && ctrlType == UIA_GroupControlTypeId)
        {
            // Group 兜底时要求必须带明显输入关键词或焦点，防止误中普通容器
            if (!hasFocus || h > 220) return false;
        }

        score = (isEditLike ? 130.0 : 82.0) - distToBottom * 0.55;
        if (hasFocus) score += 60.0;
        if (isFocusable) score += 28.0;
        if (w >= 260 && w <= 1160) score += 22.0;
        if (hasChatKeyword) score += 55.0;

        kind = isEditLike ? (ctrlType == UIA_EditControlTypeId ? "Edit" : "AriaTextbox")
            : (ctrlType == UIA_DocumentControlTypeId ? "Doc" : "Group");
        return true;
    }

    private IUIAutomationElement? FindComposerCardFromEdit(
        IUIAutomationElement editNode,
        IUIAutomationElement? rootNode,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        double editL,
        double editT,
        double editR,
        double editB,
        out double cardL,
        out double cardT,
        out double cardR,
        out double cardB,
        out int walkedDepth)
    {
        double winW = winRight - winLeft;
        double winH = winBottom - winTop;
        double editW = editR - editL;
        double editH = editB - editT;

        cardL = editL;
        cardR = editR;
        cardT = editT - 12.0;
        cardB = editB;
        walkedDepth = 0;

        IUIAutomationElement? bestCard = null;
        double prevL = editL;
        double prevR = editR;
        double prevT = editT;

        IUIAutomationElement? cur = editNode;
        bool ownsCur = false;

        try
        {
            for (int depth = 0; depth < 10; depth++)
            {
                IUIAutomationElement? parent = SafeGetParent(cur);
                if (ownsCur)
                {
                    SafeRelease(ref cur);
                    ownsCur = false;
                }

                if (parent is null || (rootNode is not null && SafeCompare(parent, rootNode)))
                {
                    SafeRelease(ref parent);
                    break;
                }

                bool accepted = false;
                try
                {
                    NativeMethods.RECT pr = parent.CurrentBoundingRectangle;
                    if (TryToLogicalRect(pr, scaleX, scaleY, out double pl, out double pt, out double pri, out double pb))
                    {
                        double pw = pri - pl;
                        double ph = pb - pt;

                        double leftGrow = prevL - pl;
                        double rightGrow = pri - prevR;
                        double topGrow = prevT - pt;

                        // 若单层父容器同时把左右各扩出去 > 55px 且总宽暴涨 > 140px，说明已跳出圆角输入框卡片进入整栏容器
                        bool jumpedOutToColumn = leftGrow > 55 && rightGrow > 55 && (pw - (prevR - prevL)) > 140;

                        bool horizontallyReasonable =
                            !jumpedOutToColumn &&
                            pl >= winLeft + 2 &&
                            pri <= winRight - 2 &&
                            pw >= editW - 4 &&
                            pw <= Math.Min(winW * 0.92, editW + 260) &&
                            (editL - pl) <= 140 &&
                            (pri - editR) <= 180;

                        // 纵向同时兼容 1 行短输入框与 15 行长输入框：关注卡片相对输入区的额外余量，而不是写死绝对高度
                        bool verticallyTightCard =
                            pt <= editT + 2 &&
                            (editT - pt) <= 44 &&
                            topGrow <= 36 &&
                            pb >= editB - 2 &&
                            (pb - editB) <= 104 &&
                            ph <= Math.Min(winH * 0.74, editH + 150) &&
                            pb <= winBottom - 2;

                        if (horizontallyReasonable && verticallyTightCard)
                        {
                            SafeRelease(ref bestCard);
                            bestCard = parent;
                            cardL = pl;
                            cardR = pri;
                            cardT = pt;
                            cardB = pb;
                            prevL = pl;
                            prevR = pri;
                            prevT = pt;
                            walkedDepth = depth + 1;
                            cur = parent;
                            ownsCur = false; // 所有权归 bestCard
                            accepted = true;
                        }
                    }
                }
                catch
                {
                    // 跳过异常父节点
                }

                if (!accepted)
                {
                    SafeRelease(ref parent);
                    break;
                }
            }
        }
        finally
        {
            if (ownsCur)
            {
                SafeRelease(ref cur);
            }
        }

        return bestCard;
    }

    private bool MaybeWakeChromiumAccessibility(IntPtr topHwnd, long nowMs)
    {
        if (_lastWakeMsByHwnd.TryGetValue(topHwnd, out long lastMs) && nowMs - lastMs < 3500)
        {
            return false;
        }
        _lastWakeMsByHwnd[topHwnd] = nowMs;

        var targets = new List<IntPtr> { topHwnd };
        try
        {
            NativeMethods.EnumChildWindows(topHwnd, (child, _) =>
            {
                var cls = new StringBuilder(64);
                NativeMethods.GetClassName(child, cls, cls.Capacity);
                string clsName = cls.ToString();
                if (clsName.Contains("Chrome", StringComparison.OrdinalIgnoreCase) ||
                    clsName.Contains("RenderWidget", StringComparison.OrdinalIgnoreCase) ||
                    clsName.Contains("Intermediate", StringComparison.OrdinalIgnoreCase))
                {
                    targets.Add(child);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 忽略子窗口枚举异常
        }

        foreach (IntPtr h in targets)
        {
            try
            {
                // Chromium 识别 lParam=1 与 OBJID_CLIENT(-4) 作为屏幕阅读器/UIA 激活信号
                NativeMethods.SendMessageTimeout(
                    h, NativeMethods.WM_GETOBJECT, IntPtr.Zero, new IntPtr(1),
                    NativeMethods.SMTO_ABORTIFHUNG, 120, out _);

                NativeMethods.SendMessageTimeout(
                    h, NativeMethods.WM_GETOBJECT, IntPtr.Zero, new IntPtr(NativeMethods.OBJID_CLIENT),
                    NativeMethods.SMTO_ABORTIFHUNG, 120, out _);

                Guid iid = IidIAccessible;
                int hr = NativeMethods.AccessibleObjectFromWindow(h, NativeMethods.OBJID_CLIENT, ref iid, out object? accObj);
                if (hr == 0 && accObj is not null)
                {
                    Marshal.ReleaseComObject(accObj);
                }
            }
            catch
            {
                // 忽略单个窗口唤醒失败
            }
        }

        return true;
    }

    private void SetCache(IntPtr hwnd, IUIAutomationElement editEl, IUIAutomationElement? cardEl)
    {
        ClearCache();
        _cachedHwnd = hwnd;
        _cachedEdit = editEl;
        _cachedCard = cardEl;
    }

    private void ClearCache()
    {
        SafeRelease(ref _cachedCard);
        SafeRelease(ref _cachedEdit);
    }

    private IUIAutomationElement? SafeElementFromHandle(IntPtr hwnd)
    {
        if (_uia is null || hwnd == IntPtr.Zero) return null;
        try
        {
            return _uia.ElementFromHandle(hwnd);
        }
        catch
        {
            return null;
        }
    }

    private IUIAutomationElement? SafeGetParent(IUIAutomationElement? el)
    {
        if (_rawWalker is null || el is null) return null;
        try
        {
            return _rawWalker.GetParentElement(el);
        }
        catch
        {
            return null;
        }
    }

    private bool SafeCompare(IUIAutomationElement a, IUIAutomationElement b)
    {
        if (_uia is null) return false;
        try
        {
            return _uia.CompareElements(a, b) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? SafeGetString(Func<string?> getter)
    {
        try
        {
            return getter();
        }
        catch
        {
            return null;
        }
    }

    private static bool TryToLogicalRect(
        NativeMethods.RECT r,
        double scaleX,
        double scaleY,
        out double l,
        out double t,
        out double ri,
        out double b)
    {
        l = r.Left / scaleX;
        t = r.Top / scaleY;
        ri = r.Right / scaleX;
        b = r.Bottom / scaleY;
        return ri > l && b > t && !double.IsNaN(l) && !double.IsInfinity(l);
    }

    private static void SafeRelease<T>(ref T? obj) where T : class
    {
        if (obj is null) return;
        try
        {
            if (Marshal.IsComObject(obj))
            {
                Marshal.ReleaseComObject(obj);
            }
        }
        catch
        {
            // ignore
        }
        obj = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wakeSignal.Set();
        try
        {
            _workerThread.Join(300);
        }
        catch
        {
            // ignore
        }
        _wakeSignal.Dispose();
    }

    // =========================================================================
    // 原生 COM UIA3 接口定义（方法槽顺序严格对照 Windows 10 SDK UIAutomationClient.idl）
    // =========================================================================

    [ComImport]
    [Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition
    {
    }

    [ComImport]
    [Guid("14314595-b4bc-4055-95f2-58f2e42c9855")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [ComImport]
    [Guid("4042c624-389c-4afc-a630-9df854a541fc")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTreeWalker
    {
        IUIAutomationElement? GetParentElement(IUIAutomationElement element);
        IUIAutomationElement? GetFirstChildElement(IUIAutomationElement element);
        IUIAutomationElement? GetLastChildElement(IUIAutomationElement element);
        IUIAutomationElement? GetNextSiblingElement(IUIAutomationElement element);
        IUIAutomationElement? GetPreviousSiblingElement(IUIAutomationElement element);
        IUIAutomationElement? NormalizeElement(IUIAutomationElement element);
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        IntPtr GetRuntimeId();
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        IUIAutomationElementArray? FindAll(int scope, IUIAutomationCondition condition);
        IUIAutomationElement? FindFirstBuildCache(int scope, IUIAutomationCondition condition, IntPtr cacheRequest);
        IUIAutomationElementArray? FindAllBuildCache(int scope, IUIAutomationCondition condition, IntPtr cacheRequest);
        IUIAutomationElement? BuildUpdatedCache(IntPtr cacheRequest);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValue(int propertyId);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCachedPropertyValue(int propertyId);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue);
        IntPtr GetCurrentPatternAs(int patternId, ref Guid riid);
        IntPtr GetCachedPatternAs(int patternId, ref Guid riid);
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int patternId);
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCachedPattern(int patternId);
        IUIAutomationElement? GetCachedParent();
        IUIAutomationElementArray? GetCachedChildren();

        int CurrentProcessId { get; }
        int CurrentControlType { get; }
        string? CurrentLocalizedControlType { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentName { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentAcceleratorKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentAccessKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int CurrentHasKeyboardFocus { get; }
        int CurrentIsKeyboardFocusable { get; }
        int CurrentIsEnabled { get; }
        string? CurrentAutomationId { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentClassName { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentHelpText { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int CurrentCulture { get; }
        int CurrentIsControlElement { get; }
        int CurrentIsContentElement { get; }
        int CurrentIsPassword { get; }
        IntPtr CurrentNativeWindowHandle { get; }
        string? CurrentItemType { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int CurrentIsOffscreen { get; }
        int CurrentOrientation { get; }
        string? CurrentFrameworkId { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int CurrentIsRequiredForForm { get; }
        string? CurrentItemStatus { [return: MarshalAs(UnmanagedType.BStr)] get; }
        NativeMethods.RECT CurrentBoundingRectangle { get; }
        IUIAutomationElement? CurrentLabeledBy { get; }
        string? CurrentAriaRole { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string? CurrentAriaProperties { [return: MarshalAs(UnmanagedType.BStr)] get; }
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2);
        int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2);
        IUIAutomationElement? GetRootElement();
        IUIAutomationElement? ElementFromHandle(IntPtr hwnd);
        IUIAutomationElement? ElementFromPoint(NativeMethods.POINT pt);
        IUIAutomationElement? GetFocusedElement();
        IUIAutomationElement? GetRootElementBuildCache(IntPtr cacheRequest);
        IUIAutomationElement? ElementFromHandleBuildCache(IntPtr hwnd, IntPtr cacheRequest);
        IUIAutomationElement? ElementFromPointBuildCache(NativeMethods.POINT pt, IntPtr cacheRequest);
        IUIAutomationElement? GetFocusedElementBuildCache(IntPtr cacheRequest);
        IUIAutomationTreeWalker CreateTreeWalker(IUIAutomationCondition condition);
        IUIAutomationTreeWalker ControlViewWalker { get; }
        IUIAutomationTreeWalker ContentViewWalker { get; }
        IUIAutomationTreeWalker RawViewWalker { get; }
        IUIAutomationCondition RawViewCondition { get; }
        IUIAutomationCondition ControlViewCondition { get; }
        IUIAutomationCondition ContentViewCondition { get; }
        IntPtr CreateCacheRequest();
        IUIAutomationCondition CreateTrueCondition();
        IUIAutomationCondition CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
        IUIAutomationCondition CreatePropertyConditionEx(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, int flags);
        IUIAutomationCondition CreateAndCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
        IUIAutomationCondition CreateAndConditionFromArray(IntPtr conditions);
        IUIAutomationCondition CreateAndConditionFromNativeArray(IntPtr conditions, int conditionCount);
        IUIAutomationCondition CreateOrCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
    }
}
