using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AemeathLauncher;

public partial class PetWindow : Window
{
    private const string SkinSword = "sword";
    private const string SkinBlank = "blank";

    // 点击气泡台词（自然温和 + 轻幽默）
    private static readonly string[] SwordClickLines =
    [
        "刚写完这一段？歇口气的功夫还是有的。",
        "别盯太久屏幕了，抬头看看远处吧。",
        "风挺舒服的，今天写得顺手吗？",
        "不着急，慢慢理清楚就行。",
        "纸飞机折好了，等你想歇会儿再放。",
        "卡住的话，换个角度看看也许就通了。",
        "这把木剑虽然砍不动 bug，撑撑场面还是够的。",
        "天色不早了，记得留点时间给自己。"
    ];

    private static readonly string[] BlankClickLines =
    [
        "……我在看你写，没走神。大概。",
        "行吧，这个问题看起来确实有点难缠。",
        "先喝口水吧，急着改容易多写两个坑。",
        "猫都快睡着了，你还不歇吗。",
        "刚刚那行，要不再看一眼？",
        "安静待一会儿也挺好的。",
        "嗯，我在听。虽然看起来像在发呆。",
        "实在不想动的话，发会儿呆也没关系。"
    ];

    // 拖动语音包：拎起 / 晃久了 / 放下（分形态，自然不尬）
    private static readonly string[] SwordDragStartLines =
    [
        "诶、慢点拎，裙摆要飘起来了。",
        "要去哪边？我抓稳木剑了。",
        "轻一点，头上的呆毛要被扯歪了。",
        "挪个位吗？行，你带路。",
        "等等，我还没站稳呢。"
    ];

    private static readonly string[] BlankDragStartLines =
    [
        "……被拎起来了。",
        "猫差点掉下去，慢点。",
        "行吧，随你摆布。",
        "又搬家？这次去哪头。",
        "（安静地被提着走）"
    ];

    private static readonly string[] SwordDragLongLines =
    [
        "晃得有点晕了……快放我下来啦。",
        "左边右边都看过了，决定好停哪没？",
        "别拿我当滑块滑来滑去呀。",
        "再转两圈我就要头晕了哦。"
    ];

    private static readonly string[] BlankDragLongLines =
    [
        "……你是在拿我当进度条拖吗。",
        "差不多得了，猫都晕车了。",
        "再晃我就真开始发呆了。",
        "来回挪了这么久，其实放哪都行。"
    ];

    private static readonly string[] SwordDragDropLines =
    [
        "嗯，这边视野挺好的。",
        "落地。离输入框刚刚好。",
        "行，那我先待在这边看你写。",
        "总算脚踏实地了。",
        "这个位置不错，不会挡着你打字。"
    ];

    private static readonly string[] BlankDragDropLines =
    [
        "着陆。继续发呆。",
        "嗯，这个位置不挡字。",
        "放下了？那我就不动了。",
        "好，这边安静，挺不错。",
        "稳了，别再拎我了。"
    ];

    private readonly string _rootDir;
    private readonly LauncherConfig _config;
    private readonly bool _standaloneTest;
    private double _enforceMaximizeUntilSec;
    private EventWaitHandle? _ensureMaxEvent;
    private readonly Random _rng = new();
    private readonly PetSoundPlayer _soundPlayer;
    private readonly Dictionary<string, int> _lastLineIdxByPool = new(StringComparer.Ordinal);

    private BitmapImage? _swordBitmap;
    private BitmapImage? _blankBitmap;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private WinForms.NotifyIcon? _trayIcon;
    private ContextMenu? _petContextMenu;

    private DispatcherTimer? _trackTimer;
    private DispatcherTimer? _bubbleHideTimer;
    private DispatcherTimer? _autoSwitchTimer;

    private readonly Stopwatch _animClock = Stopwatch.StartNew();
    private double _lastFrameSec;
    private double _hopStartSec = -10.0;
    private double _landStartSec = -10.0;
    private double _flipStartSec = -10.0;
    private bool _flipSwappedSkin;
    private string _pendingSkinAfterFlip = SkinSword;
    private bool _isHovered;
    private bool _isBubbleVisible;

    // 窗口锚定与对话框上沿轨道状态
    private bool _userHidden;
    private bool _isMenuOpen;
    private bool _isPointerDown;
    private bool _isDragging;
    private bool _isCalibratingRail;
    private bool _armedCalibration;
    private NativeMethods.POINT _dragStartCursorPx;
    private double _dragStartRailPos;
    private double _dragStartRailOffsetY;
    private double _dragStartFallbackBottom;
    private double _dragStartWinLeft;
    private double _dragStartWinTop;
    private double _dragStartedSec;
    private bool _dragLongBubbleShown;
    private double _lastDragCursorX;
    private double _dragSwayAngle;
    private double _currentScaleX = 1.0;
    private double _currentScaleY = 1.0;
    private double _lastWinLeft;
    private double _lastWinTop;
    private double _lastWinRight;
    private double _lastWinBottom;
    private bool _hasTargetBounds;
    private long _lastClickMs;
    private int _missingProcessTicks;
    private bool _isClosing;

    // 通过 Windows UI Automation 自动探测 Antigravity 对话输入框上沿
    private readonly object _composerLock = new();
    private bool _hasComposerBounds;
    private double _composerLeft;
    private double _composerRight;
    private double _composerTop;
    private string _lastUiaDebugLine = "none";
    private string _lastWrittenDebugSnapshot = string.Empty;
    private int _uiaProbeBusy;
    private long _lastUiaProbeMs;
    private IntPtr _lastTargetHwnd;
    private double _lastProbeWinW;
    private double _lastProbeWinH;

    // 对话框上沿水平位置与非人机“小跳步”状态
    private double _railPos;
    private double _railUsableSpan;
    private bool _hopMoving;
    private double _hopMoveStartSec;
    private double _hopMoveDuration = 0.36;
    private double _hopMoveFromPos;
    private double _hopMoveToPos;
    private int _hopMoveDir = 1;
    private int _hopsRemainingInBurst;
    private double _nextHopSec = 6.0;

    // 菜单项引用，便于同步勾选状态
    private MenuItem? _miSkinSword;
    private MenuItem? _miSkinBlank;
    private MenuItem? _miPatrol;
    private MenuItem? _miSound;
    private MenuItem? _miFlip;
    private MenuItem? _miAutoSwitch;
    private MenuItem? _miSizeSmall;
    private MenuItem? _miSizeMedium;
    private MenuItem? _miSizeLarge;

    public PetWindow(
        string rootDir,
        LauncherConfig config,
        bool standaloneTest = false,
        bool enforceMaximizeAfterLaunch = false)
    {
        _rootDir = rootDir;
        _config = config;
        _standaloneTest = standaloneTest;
        _enforceMaximizeUntilSec = enforceMaximizeAfterLaunch && !standaloneTest ? 6.5 : 0.0;
        _ensureMaxEvent = !standaloneTest ? AntigravityProcessManager.OpenOrCreateEnsureMaxEvent() : null;
        _soundPlayer = new PetSoundPlayer(rootDir);
        _railPos = Math.Clamp(_config.Pet.RailPos, 0.0, 1.0);

        InitializeComponent();

        LoadBitmaps();
        BuildContextMenu();
        ApplyPetVisualSettings(saveConfig: false);
        InitTrayIcon();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnWindowClosed;
    }

    private void LoadBitmaps()
    {
        string assetsDir = Path.Combine(_rootDir, "assets");
        _swordBitmap = LoadBitmapSafe(Path.Combine(assetsDir, "pet_aemeath_sword.png"));
        _blankBitmap = LoadBitmapSafe(Path.Combine(assetsDir, "pet_aemeath_blank.png"));
    }

    private static BitmapImage? LoadBitmapSafe(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            // 点击或拖动小爱时不抢占 Antigravity 输入框焦点
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _lastFrameSec = _animClock.Elapsed.TotalSeconds;
        _nextHopSec = _lastFrameSec + 6.0 + _rng.NextDouble() * 5.0;
        CompositionTarget.Rendering += OnAnimationFrame;

        _trackTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _trackTimer.Tick += OnTrackTick;
        _trackTimer.Start();

        _autoSwitchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(4.5)
        };
        _autoSwitchTimer.Tick += (_, _) =>
        {
            if (_config.Pet.AutoRandomSwitch && Visibility == Visibility.Visible && !_isDragging)
            {
                string next = IsBlankSkin() ? SkinSword : SkinBlank;
                StartSkinFlip(next, playSound: false);
            }
        };
        _autoSwitchTimer.Start();

        UpdateAnchorAndVisibility();
    }

    private bool IsBlankSkin() =>
        string.Equals(_config.Pet.Skin, SkinBlank, StringComparison.OrdinalIgnoreCase);

    private void ApplyPetVisualSettings(bool saveConfig)
    {
        double size = Math.Clamp(_config.Pet.Size, 56, 180);
        _config.Pet.Size = size;

        PetSpriteContainer.Width = size;
        PetSpriteContainer.Height = size;

        Width = Math.Max(size + 162, 260);
        Height = size + 84;

        PetImage.Source = IsBlankSkin() ? (_blankBitmap ?? _swordBitmap) : (_swordBitmap ?? _blankBitmap);
        PetFlipScale.ScaleX = _config.Pet.FlipHorizontal ? -1.0 : 1.0;
        Opacity = Math.Clamp(_config.Pet.Opacity, 0.35, 1.0);

        SyncMenuChecks();

        if (_hasTargetBounds && !_isDragging)
        {
            ApplyWindowPositionFromTargetBounds();
        }

        if (saveConfig)
        {
            _config.Save(_rootDir);
        }
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("AemeathContextMenuStyle")
        };

        menu.Opened += (_, _) => _isMenuOpen = true;
        menu.Closed += (_, _) => _isMenuOpen = false;

        Style sepStyle = (Style)FindResource("AemeathSeparatorStyle");

        _miSkinSword = CreateMenuItem("切换：挥剑小爱（正面）", () => StartSkinFlip(SkinSword, playSound: true));
        _miSkinBlank = CreateMenuItem("切换：空眼小爱", () => StartSkinFlip(SkinBlank, playSound: true));
        menu.Items.Add(_miSkinSword);
        menu.Items.Add(_miSkinBlank);
        menu.Items.Add(new Separator { Style = sepStyle });

        _miPatrol = CreateMenuItem("偶尔在对话框上沿小跳溜达", TogglePatrol);
        _miSound = CreateMenuItem("拖动与点击微音效/语音包", ToggleSound);
        menu.Items.Add(_miPatrol);
        menu.Items.Add(_miSound);
        menu.Items.Add(new Separator { Style = sepStyle });

        menu.Items.Add(CreateMenuItem("校准轨道高度（拖一次放准对话框上沿）", ArmRailCalibration));
        menu.Items.Add(CreateMenuItem("停在对话框左侧", () => SnapToRailPosition(0.14)));
        menu.Items.Add(CreateMenuItem("停在对话框中间", () => SnapToRailPosition(0.50)));
        menu.Items.Add(CreateMenuItem("停在对话框右侧", () => SnapToRailPosition(0.84)));
        menu.Items.Add(CreateMenuItem("高度微调：上移 6px", () => AdjustRailOffsetY(-6)));
        menu.Items.Add(CreateMenuItem("高度微调：下移 6px", () => AdjustRailOffsetY(6)));
        menu.Items.Add(CreateMenuItem("轨道宽度：加宽 40px", () => AdjustRailExtraWidth(40)));
        menu.Items.Add(CreateMenuItem("轨道宽度：缩窄 40px", () => AdjustRailExtraWidth(-40)));
        menu.Items.Add(CreateMenuItem("重置自动对齐", ResetRailAlignment));
        menu.Items.Add(new Separator { Style = sepStyle });

        _miSizeSmall = CreateMenuItem("大小：小巧 (68px)", () => SetPetSize(68));
        _miSizeMedium = CreateMenuItem("大小：标准 (88px)", () => SetPetSize(88));
        _miSizeLarge = CreateMenuItem("大小：偏大 (112px)", () => SetPetSize(112));
        menu.Items.Add(_miSizeSmall);
        menu.Items.Add(_miSizeMedium);
        menu.Items.Add(_miSizeLarge);
        menu.Items.Add(new Separator { Style = sepStyle });

        _miFlip = CreateMenuItem("水平翻转朝向", ToggleFlipHorizontal);
        _miAutoSwitch = CreateMenuItem("偶尔自动切形态", ToggleAutoRandomSwitch);
        menu.Items.Add(_miFlip);
        menu.Items.Add(_miAutoSwitch);
        menu.Items.Add(new Separator { Style = sepStyle });

        menu.Items.Add(CreateMenuItem("暂时隐藏（托盘可恢复）", () => SetUserHidden(true)));
        menu.Items.Add(CreateMenuItem("退出小宠物", ExitPet));

        _petContextMenu = menu;
        SyncMenuChecks();
    }

    private MenuItem CreateMenuItem(string header, Action onClick)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)FindResource("AemeathMenuItemStyle")
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void SyncMenuChecks()
    {
        if (_miSkinSword is not null) _miSkinSword.IsChecked = !IsBlankSkin();
        if (_miSkinBlank is not null) _miSkinBlank.IsChecked = IsBlankSkin();
        if (_miPatrol is not null) _miPatrol.IsChecked = _config.Pet.PatrolEnabled;
        if (_miSound is not null) _miSound.IsChecked = _config.Pet.SoundEnabled;
        if (_miFlip is not null) _miFlip.IsChecked = _config.Pet.FlipHorizontal;
        if (_miAutoSwitch is not null) _miAutoSwitch.IsChecked = _config.Pet.AutoRandomSwitch;
        if (_miSizeSmall is not null) _miSizeSmall.IsChecked = Math.Abs(_config.Pet.Size - 68) < 8;
        if (_miSizeMedium is not null) _miSizeMedium.IsChecked = Math.Abs(_config.Pet.Size - 88) < 10;
        if (_miSizeLarge is not null) _miSizeLarge.IsChecked = Math.Abs(_config.Pet.Size - 112) < 14;
    }

    private void InitTrayIcon()
    {
        try
        {
            string iconPath = Path.Combine(_rootDir, "assets", "pet_tray.ico");
            Drawing.Icon icon = File.Exists(iconPath)
                ? new Drawing.Icon(iconPath)
                : Drawing.SystemIcons.Application;

            var trayMenu = new WinForms.ContextMenuStrip();
            trayMenu.Items.Add("显示 / 隐藏小爱", null, (_, _) => Dispatcher.Invoke(() => SetUserHidden(!_userHidden)));
            trayMenu.Items.Add("切换形态（挥剑 ↔ 空眼）", null, (_, _) => Dispatcher.Invoke(() =>
            {
                SetUserHidden(false);
                StartSkinFlip(IsBlankSkin() ? SkinSword : SkinBlank, playSound: true);
            }));
            trayMenu.Items.Add("校准对话框轨道高度", null, (_, _) => Dispatcher.Invoke(() =>
            {
                SetUserHidden(false);
                ArmRailCalibration();
            }));
            trayMenu.Items.Add("开关：偶尔小跳溜达", null, (_, _) => Dispatcher.Invoke(TogglePatrol));
            trayMenu.Items.Add("开关：拖动微音效/语音包", null, (_, _) => Dispatcher.Invoke(ToggleSound));
            trayMenu.Items.Add(new WinForms.ToolStripSeparator());
            trayMenu.Items.Add("大小：小巧 (68px)", null, (_, _) => Dispatcher.Invoke(() => SetPetSize(68)));
            trayMenu.Items.Add("大小：标准 (88px)", null, (_, _) => Dispatcher.Invoke(() => SetPetSize(88)));
            trayMenu.Items.Add("大小：偏大 (112px)", null, (_, _) => Dispatcher.Invoke(() => SetPetSize(112)));
            trayMenu.Items.Add("重置自动对齐", null, (_, _) => Dispatcher.Invoke(ResetRailAlignment));
            trayMenu.Items.Add(new WinForms.ToolStripSeparator());
            trayMenu.Items.Add("退出小爱小宠物", null, (_, _) => Dispatcher.Invoke(ExitPet));

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = icon,
                Text = "爱弥斯小宠物 (对话框伴侣)",
                Visible = true,
                ContextMenuStrip = trayMenu
            };

            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.Invoke(() => SetUserHidden(!_userHidden));
                }
            };
        }
        catch
        {
            // 忽略托盘创建异常
        }
    }

    private void OnTrackTick(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        UpdateAnchorAndVisibility();
    }

    private void UpdateAnchorAndVisibility()
    {
        IntPtr targetHwnd = AntigravityProcessManager.FindActiveMainWindowHandle(
            out bool hasAntigravityProcess,
            out bool isAntigravityFg);

        if (!hasAntigravityProcess)
        {
            if (!_standaloneTest)
            {
                _missingProcessTicks++;
                if (_missingProcessTicks > 125) // 约 5 秒无 Antigravity 进程则自动退出
                {
                    ExitPet();
                    return;
                }
            }
            SetPetVisible(false);
            return;
        }

        _missingProcessTicks = 0;

        // 优先处理来自开机动画的跨进程最大化守护信号（不依赖小宠物可见性或前台状态）
        if (!_standaloneTest && _config.MaximizeOnLaunch)
        {
            try
            {
                if (_ensureMaxEvent is not null && _ensureMaxEvent.WaitOne(0))
                {
                    _enforceMaximizeUntilSec = _animClock.Elapsed.TotalSeconds + 6.5;
                    AntigravityProcessManager.LogLaunchDebug(_rootDir, "PetWindow received EnsureMax signal (guard=6.5s)");
                }
            }
            catch
            {
                // 忽略事件等待异常
            }

            if (_enforceMaximizeUntilSec > 0.0)
            {
                if (_animClock.Elapsed.TotalSeconds <= _enforceMaximizeUntilSec)
                {
                    AntigravityProcessManager.PrepareAllMaximizedBehindSplash(
                        asyncOnly: false,
                        debugRoot: _rootDir,
                        source: "pet-guard");
                }
                else
                {
                    _enforceMaximizeUntilSec = 0.0;
                    AntigravityProcessManager.LogLaunchDebug(_rootDir, "PetWindow EnsureMax guard finished");
                }
            }
        }

        if (targetHwnd == IntPtr.Zero ||
            !NativeMethods.IsWindow(targetHwnd) ||
            !NativeMethods.IsWindowVisible(targetHwnd) ||
            NativeMethods.IsIconic(targetHwnd))
        {
            SetPetVisible(false);
            return;
        }

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        bool isSelfFg = false;
        if (fgHwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPid);
            isSelfFg = fgPid == (uint)Environment.ProcessId;
        }

        bool shouldShow = !_userHidden && (isAntigravityFg || isSelfFg || _isDragging || _isMenuOpen);
        if (!shouldShow)
        {
            SetPetVisible(false);
            return;
        }

        NativeMethods.RECT rect;
        int hr = NativeMethods.DwmGetWindowAttribute(
            targetHwnd,
            NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
            out rect,
            Marshal.SizeOf<NativeMethods.RECT>());
        if (hr != 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            if (!NativeMethods.GetWindowRect(targetHwnd, out rect))
            {
                return;
            }
        }

        (_currentScaleX, _currentScaleY) = GetWindowDpiScale(targetHwnd);
        _lastWinLeft = rect.Left / _currentScaleX;
        _lastWinTop = rect.Top / _currentScaleY;
        _lastWinRight = rect.Right / _currentScaleX;
        _lastWinBottom = rect.Bottom / _currentScaleY;
        _hasTargetBounds = true;

        MaybeScheduleComposerProbe(targetHwnd);

        if (!_isCalibratingRail)
        {
            ApplyWindowPositionFromTargetBounds();
        }
        SetPetVisible(true);
    }

    private void MaybeScheduleComposerProbe(IntPtr targetHwnd)
    {
        long nowMs = Environment.TickCount64;
        double winW = _lastWinRight - _lastWinLeft;
        double winH = _lastWinBottom - _lastWinTop;
        bool geometryChanged =
            targetHwnd != _lastTargetHwnd ||
            Math.Abs(winW - _lastProbeWinW) > 6.0 ||
            Math.Abs(winH - _lastProbeWinH) > 6.0;

        if (!geometryChanged && nowMs - _lastUiaProbeMs < 900)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _uiaProbeBusy, 1, 0) != 0)
        {
            return;
        }

        _lastUiaProbeMs = nowMs;
        _lastTargetHwnd = targetHwnd;
        _lastProbeWinW = winW;
        _lastProbeWinH = winH;

        double scaleX = _currentScaleX;
        double scaleY = _currentScaleY;
        double winLeft = _lastWinLeft;
        double winTop = _lastWinTop;
        double winRight = _lastWinRight;
        double winBottom = _lastWinBottom;

        _ = Task.Run(() =>
        {
            try
            {
                bool found = TryFindComposerRectViaUia(
                    targetHwnd, scaleX, scaleY, winLeft, winTop, winRight, winBottom,
                    out double cLeft, out double cRight, out double cTop, out string uiaDebug);

                lock (_composerLock)
                {
                    _lastUiaDebugLine = uiaDebug;
                    if (found)
                    {
                        _composerLeft = cLeft;
                        _composerRight = cRight;
                        _composerTop = cTop;
                        _hasComposerBounds = true;
                    }
                    else
                    {
                        _hasComposerBounds = false;
                    }
                }
            }
            catch
            {
                // UIA 探测失败时静默回退到固定轨道
            }
            finally
            {
                Interlocked.Exchange(ref _uiaProbeBusy, 0);
            }
        });
    }

    private static bool TryFindComposerRectViaUia(
        IntPtr hwnd,
        double scaleX,
        double scaleY,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom,
        out double railLeft,
        out double railRight,
        out double railTop,
        out string debugInfo)
    {
        railLeft = 0;
        railRight = 0;
        railTop = 0;
        debugInfo = "no-root";

        AutomationElement? root = AutomationElement.FromHandle(hwnd);
        if (root is null) return false;

        double winW = winRight - winLeft;
        double winH = winBottom - winTop;
        if (winW < 260 || winH < 200)
        {
            debugInfo = $"win-too-small:{winW:F0}x{winH:F0}";
            return false;
        }

        // 先匹配 Edit 控件；若 Electron 将 contenteditable 暴露为小尺寸可聚焦 Document，则作二次精准兜底
        AutomationElement? bestNode = null;
        double bestScore = double.NegativeInfinity;
        double bestL = 0, bestT = 0, bestR = 0, bestB = 0;
        string bestType = "";
        int scannedEditCount = 0;
        int scannedDocCount = 0;

        void EvaluateCandidates(AutomationElementCollection? nodes, bool strictSmallDocOnly)
        {
            if (nodes is null) return;
            for (int i = 0; i < nodes.Count; i++)
            {
                AutomationElement? node = nodes[i];
                if (node is null) continue;

                try
                {
                    if (node.Current.IsOffscreen || !node.Current.IsEnabled) continue;
                    if (strictSmallDocOnly && !node.Current.IsKeyboardFocusable) continue;

                    Rect r = node.Current.BoundingRectangle;
                    if (r.IsEmpty || double.IsNaN(r.Left) || r.Width <= 0 || r.Height <= 0) continue;

                    double l = r.Left / scaleX;
                    double t = r.Top / scaleY;
                    double ri = r.Right / scaleX;
                    double b = r.Bottom / scaleY;
                    double w = ri - l;
                    double h = b - t;

                    if (l < winLeft - 4 || ri > winRight + 4 || t < winTop || b > winBottom + 4) continue;
                    if (w < 170 || w > winW * (strictSmallDocOnly ? 0.85 : 0.90)) continue;
                    double maxH = strictSmallDocOnly ? 160.0 : Math.Min(300, winH * 0.38);
                    if (h < 18 || h > maxH) continue;

                    // 必须位于窗口下半部的聊天输入框区域
                    double distToBottom = winBottom - b;
                    if (t < winTop + winH * (strictSmallDocOnly ? 0.55 : 0.50)) continue;
                    if (distToBottom < 8 || distToBottom > 240) continue;

                    string name = (node.Current.Name ?? string.Empty).ToLowerInvariant();
                    if (name.Contains("editor content") || name.Contains("terminal") ||
                        name.Contains("find") || name.Contains("search") || name.Contains("replace"))
                    {
                        continue;
                    }

                    double score = (strictSmallDocOnly ? 90.0 : 120.0) - distToBottom * 0.65;
                    if (node.Current.IsKeyboardFocusable) score += 30.0;
                    if (w >= 260 && w <= 1040) score += 20.0;
                    if (name.Contains("ask") || name.Contains("chat") || name.Contains("message") ||
                        name.Contains("prompt") || name.Contains("input") || name.Contains("对话") ||
                        name.Contains("输入") || name.Contains("消息") || name.Contains("anything"))
                    {
                        score += 50.0;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestNode = node;
                        bestL = l;
                        bestT = t;
                        bestR = ri;
                        bestB = b;
                        bestType = strictSmallDocOnly ? "Document" : "Edit";
                    }
                }
                catch
                {
                    // 跳过已失效节点
                }
            }
        }

        var editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        AutomationElementCollection? editNodes = root.FindAll(TreeScope.Descendants, editCond);
        scannedEditCount = editNodes?.Count ?? 0;
        EvaluateCandidates(editNodes, strictSmallDocOnly: false);

        if (bestNode is null)
        {
            var docCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
            AutomationElementCollection? docNodes = root.FindAll(TreeScope.Descendants, docCond);
            scannedDocCount = docNodes?.Count ?? 0;
            EvaluateCandidates(docNodes, strictSmallDocOnly: true);
        }

        if (bestNode is null)
        {
            debugInfo = $"not-found(edits={scannedEditCount},docs={scannedDocCount})";
            return false;
        }

        railLeft = bestL;
        railRight = bestR;
        // 基准顶边先贴近输入区顶部（避免凭空抬高 12px 浮空）
        railTop = bestT - 8.0;
        int walkedDepth = 0;
        double bestW = bestR - bestL;

        // 向上查找最多 7 层外层圆角对话框卡片：横向完整包住卡片左右边，纵向严格限制在输入框卡片内
        try
        {
            AutomationElement? cur = bestNode;
            for (int depth = 0; depth < 7; depth++)
            {
                AutomationElement? parent = TreeWalker.RawViewWalker.GetParent(cur);
                if (parent is null || parent == root) break;

                Rect pr = parent.Current.BoundingRectangle;
                if (!pr.IsEmpty && !double.IsNaN(pr.Left) && pr.Width > 0 && pr.Height > 0)
                {
                    double pl = pr.Left / scaleX;
                    double pt = pr.Top / scaleY;
                    double pri = pr.Right / scaleX;
                    double pb = pr.Bottom / scaleY;
                    double pw = pri - pl;
                    double ph = pb - pt;

                    bool horizontallyReasonable =
                        pl >= winLeft + 4 &&
                        pri <= winRight - 4 &&
                        pw >= bestW - 4 &&
                        pw <= Math.Min(winW * 0.90, bestW + 260) &&
                        (bestL - pl) <= 160 &&
                        (pri - bestR) <= 180;

                    bool verticallyTightCard =
                        ph <= Math.Min(260, winH * 0.36) &&
                        pt >= bestT - 34 &&
                        pt <= bestT + 2 &&
                        pb >= bestB - 2 &&
                        pb <= winBottom - 2;

                    if (horizontallyReasonable && verticallyTightCard)
                    {
                        railLeft = Math.Min(railLeft, pl);
                        railRight = Math.Max(railRight, pri);
                        // 顶边不越过 bestT-12，防止外层透明 padding / mascot 舞台把小爱顶高
                        railTop = Math.Max(pt, bestT - 12.0);
                        walkedDepth = depth + 1;
                        cur = parent;
                        continue;
                    }
                }
                break;
            }
        }
        catch
        {
            // 保留已匹配的输入框边框
        }

        debugInfo = $"UIA({bestType},edits={scannedEditCount},docs={scannedDocCount}) edit=[{bestL:F0},{bestT:F0},{bestR:F0},{bestB:F0}] depth={walkedDepth} card=[{railLeft:F0},{railTop:F0},{railRight:F0}]";
        return railRight - railLeft >= 160;
    }

    private double GetSpriteHorizontalInset(double petSize)
    {
        BitmapImage? bmp = IsBlankSkin() ? (_blankBitmap ?? _swordBitmap) : (_swordBitmap ?? _blankBitmap);
        if (bmp is null || bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0)
        {
            return petSize * 0.11;
        }

        double aspect = (double)bmp.PixelWidth / bmp.PixelHeight;
        double renderedW = aspect >= 1.0 ? petSize : petSize * aspect;
        return Math.Max(0.0, (petSize - renderedW) * 0.5);
    }

    private void GetEffectiveRailBounds(out double railLeft, out double railRight, out double railTop, out bool fromUia)
    {
        lock (_composerLock)
        {
            if (_hasComposerBounds && _composerRight - _composerLeft >= 160)
            {
                railLeft = _composerLeft;
                railRight = _composerRight;
                railTop = _composerTop;
                fromUia = true;
                return;
            }
        }

        // 回退轨道：更贴合 Antigravity 常见对话框宽度（默认约 56% 窗宽，上限 880px），高度默认 116px
        fromUia = false;
        double winW = Math.Max(320, _lastWinRight - _lastWinLeft);
        double railWidth = Math.Clamp(winW * 0.56, 320, 880);
        double centerRatio = Math.Clamp(_config.Pet.FallbackRailCenterRatio, 0.15, 0.85);
        double centerX = _lastWinLeft + winW * centerRatio;

        railLeft = Math.Clamp(centerX - railWidth * 0.5, _lastWinLeft + 16.0, Math.Max(_lastWinLeft + 16.0, _lastWinRight - railWidth - 16.0));
        railRight = Math.Min(_lastWinRight - 16.0, railLeft + railWidth);
        railTop = _lastWinBottom - Math.Clamp(_config.Pet.FallbackRailBottom, 36.0, 360.0);
    }

    private void ApplyWindowPositionFromTargetBounds()
    {
        double petSize = _config.Pet.Size;
        double spriteSideInset = (Width - petSize) * 0.5;
        double spriteBottomInset = 6.0;
        double visualInsetX = GetSpriteHorizontalInset(petSize);

        GetEffectiveRailBounds(out double railLeft, out double railRight, out double railTop, out bool fromUia);

        double extraHalfW = Math.Clamp(_config.Pet.RailExtraWidth, -160.0, 320.0) * 0.5;
        double effLeft = railLeft - extraHalfW;
        double effRight = railRight + extraHalfW;

        // 补偿正方形容器内透明左右留白，让可见小爱真正走到对话框最左端和最右端
        double minSpriteLeft = effLeft - visualInsetX - 2.0;
        double maxSpriteLeft = Math.Max(minSpriteLeft, effRight - petSize + visualInsetX + 2.0);
        _railUsableSpan = Math.Max(0.0, maxSpriteLeft - minSpriteLeft);

        double spriteLeft = minSpriteLeft + Math.Clamp(_railPos, 0.0, 1.0) * _railUsableSpan;
        double spriteBottom = railTop + 6.0 + Math.Clamp(_config.Pet.RailOffsetY, -220.0, 220.0);

        double minLeftBound = _lastWinLeft + 4.0 - visualInsetX;
        double maxLeftBound = Math.Max(minLeftBound, _lastWinRight - petSize - 4.0 + visualInsetX);
        double minBottomBound = _lastWinTop + petSize + 36.0;
        double maxBottomBound = Math.Max(minBottomBound, _lastWinBottom - 4.0);

        spriteLeft = Math.Clamp(spriteLeft, minLeftBound, maxLeftBound);
        spriteBottom = Math.Clamp(spriteBottom, minBottomBound, maxBottomBound);

        double newLeft = spriteLeft - spriteSideInset;
        double newTop = spriteBottom - Height + spriteBottomInset;

        if (Math.Abs(Left - newLeft) > 0.35) Left = newLeft;
        if (Math.Abs(Top - newTop) > 0.35) Top = newTop;

        WriteRailDebugSnapshot(fromUia, effLeft, effRight, railTop, visualInsetX, spriteBottom);
    }

    private void WriteRailDebugSnapshot(bool fromUia, double effLeft, double effRight, double railTop, double visualInsetX, double spriteBottom)
    {
        try
        {
            string uiaLine;
            lock (_composerLock)
            {
                uiaLine = _lastUiaDebugLine;
            }

            string snapshot =
                $"source={(fromUia ? "UIA" : "Fallback")} scale={_currentScaleX:F2},{_currentScaleY:F2}\n" +
                $"win=[{_lastWinLeft:F0},{_lastWinTop:F0},{_lastWinRight:F0},{_lastWinBottom:F0}] ({_lastWinRight - _lastWinLeft:F0}x{_lastWinBottom - _lastWinTop:F0})\n" +
                $"probe={uiaLine}\n" +
                $"rail=[{effLeft:F0}..{effRight:F0}] (w={effRight - effLeft:F0}) top={railTop:F0} spriteBottom={spriteBottom:F0} insetX={visualInsetX:F1} span={_railUsableSpan:F0} offsetY={_config.Pet.RailOffsetY:F0} extraW={_config.Pet.RailExtraWidth:F0}\n";

            if (string.Equals(snapshot, _lastWrittenDebugSnapshot, StringComparison.Ordinal))
            {
                return;
            }

            _lastWrittenDebugSnapshot = snapshot;
            File.WriteAllText(Path.Combine(_rootDir, "rail_debug.txt"), snapshot);
        }
        catch
        {
            // 调试快照写入失败不影响主流程
        }
    }

    private void SetPetVisible(bool visible)
    {
        if (visible)
        {
            if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }
            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }
        else
        {
            if (Visibility == Visibility.Visible)
            {
                Visibility = Visibility.Hidden;
            }
        }
    }

    private (double ScaleX, double ScaleY) GetWindowDpiScale(IntPtr targetHwnd)
    {
        try
        {
            IntPtr hMon = NativeMethods.MonitorFromWindow(targetHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero &&
                NativeMethods.GetDpiForMonitor(
                    hMon,
                    NativeMethods.MonitorDpiType.MDT_EFFECTIVE_DPI,
                    out uint dpiX,
                    out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch
        {
            // 回退到 WPF Visual Transform
        }

        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            var m = src.CompositionTarget.TransformToDevice;
            if (m.M11 > 0 && m.M22 > 0)
            {
                return (m.M11, m.M22);
            }
        }

        return (1.0, 1.0);
    }

    private void OnAnimationFrame(object? sender, EventArgs e)
    {
        if (Visibility != Visibility.Visible) return;

        double t = _animClock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(t - _lastFrameSec, 0.0, 0.05);
        _lastFrameSec = t;

        // 0. 拖动中的长拖吐槽与轻柔物理摆动阻尼
        if (_isDragging)
        {
            if (!_isCalibratingRail && !_dragLongBubbleShown && t - _dragStartedSec >= 1.35)
            {
                _dragLongBubbleShown = true;
                ShowSpeechBubble(PickFromPool("drag_long", IsBlankSkin() ? BlankDragLongLines : SwordDragLongLines), 2800);
            }

            // 向 0 缓慢回正，避免松手前卡在歪角度
            _dragSwayAngle *= Math.Exp(-dt * 8.5);
        }
        else
        {
            _dragSwayAngle *= Math.Exp(-dt * 14.0);
            if (Math.Abs(_dragSwayAngle) < 0.05) _dragSwayAngle = 0.0;
        }

        // 1. 非人机“弹跳小碎步”（仅在开启溜达且静止空闲时，分段起跳 + 落地微压扁，不匀速滑行）
        double patrolHopY = 0.0;
        double patrolScaleX = 1.0;
        double patrolScaleY = 1.0;
        double patrolTilt = 0.0;

        bool canPatrol =
            _config.Pet.PatrolEnabled &&
            _hasTargetBounds &&
            !_isDragging &&
            !_isHovered &&
            !_isMenuOpen &&
            !_isBubbleVisible &&
            _railUsableSpan >= 48.0;

        if (!canPatrol)
        {
            _hopMoving = false;
            _hopsRemainingInBurst = 0;
        }
        else if (_hopMoving)
        {
            double p = (t - _hopMoveStartSec) / _hopMoveDuration;
            if (p >= 1.0)
            {
                _railPos = _hopMoveToPos;
                _config.Pet.RailPos = Math.Round(_railPos, 4);
                _hopMoving = false;
                ApplyWindowPositionFromTargetBounds();

                if (_hopsRemainingInBurst > 0)
                {
                    // 同一小段跳步之间留 0.18~0.34s 停顿，更像有节奏的小动物蹦跳
                    _nextHopSec = t + 0.18 + _rng.NextDouble() * 0.16;
                }
                else
                {
                    _nextHopSec = t + 6.5 + _rng.NextDouble() * 7.5;
                }
            }
            else
            {
                // 0.00~0.16 起跳蓄力微蹲；0.16~0.82 抛物线腾空平移；0.82~1.00 落地微压扁缓冲
                if (p < 0.16)
                {
                    double sq = Math.Sin((p / 0.16) * Math.PI);
                    patrolScaleX = 1.0 + 0.07 * sq;
                    patrolScaleY = 1.0 - 0.10 * sq;
                }
                else if (p < 0.82)
                {
                    double k = (p - 0.16) / 0.66;
                    double easedX = k * k * (3.0 - 2.0 * k); // smoothstep
                    _railPos = _hopMoveFromPos + (_hopMoveToPos - _hopMoveFromPos) * easedX;
                    ApplyWindowPositionFromTargetBounds();

                    double arc = Math.Sin(k * Math.PI);
                    patrolHopY = -10.5 * arc;
                    patrolScaleX = 1.0 - 0.045 * arc;
                    patrolScaleY = 1.0 + 0.065 * arc;
                    patrolTilt = _hopMoveDir * 2.6 * arc;
                }
                else
                {
                    _railPos = _hopMoveToPos;
                    ApplyWindowPositionFromTargetBounds();
                    double k = (p - 0.82) / 0.18;
                    double sq = Math.Sin(k * Math.PI);
                    patrolScaleX = 1.0 + 0.06 * sq;
                    patrolScaleY = 1.0 - 0.08 * sq;
                }
            }
        }
        else if (t >= _nextHopSec)
        {
            if (_hopsRemainingInBurst <= 0)
            {
                // 每次决定方向并连跳 1~3 小步
                _hopMoveDir = _rng.Next(2) == 0 ? -1 : 1;
                if (_railPos < 0.16) _hopMoveDir = 1;
                else if (_railPos > 0.84) _hopMoveDir = -1;
                _hopsRemainingInBurst = _rng.Next(1, 4);
            }

            double hopPx = 22.0 + _rng.NextDouble() * 14.0;
            double stepFrac = hopPx / _railUsableSpan;
            double nextPos = Math.Clamp(_railPos + _hopMoveDir * stepFrac, 0.05, 0.95);

            if (Math.Abs(nextPos - _railPos) * _railUsableSpan >= 10.0)
            {
                _hopMoveFromPos = _railPos;
                _hopMoveToPos = nextPos;
                _hopMoveDuration = 0.34 + _rng.NextDouble() * 0.06;
                _hopMoveStartSec = t;
                _hopMoving = true;
                _hopsRemainingInBurst--;
            }
            else
            {
                _hopsRemainingInBurst = 0;
                _nextHopSec = t + 5.0 + _rng.NextDouble() * 5.0;
            }
        }

        // 2. 极轻柔呼吸（静止时严格 0° 端正正面）
        double breath = Math.Sin(t * 1.9);
        double idleY = _isDragging ? -6.0 : (-1.0 * Math.Sin(t * 1.7));
        double idleScaleY = _isDragging ? 1.04 : (1.0 + 0.012 * breath);
        double idleScaleX = _isDragging ? 0.97 : (1.0 - 0.006 * breath);

        // 3. 点击弹跳（Squash & Stretch）
        double clickHopY = 0;
        double clickScaleX = 1.0;
        double clickScaleY = 1.0;
        double dtHop = t - _hopStartSec;
        if (dtHop >= 0 && dtHop < 0.40)
        {
            double p = dtHop / 0.40;
            double jumpArc = Math.Sin(p * Math.PI);
            clickHopY = -12.0 * jumpArc;
            if (p < 0.18)
            {
                double sq = Math.Sin((p / 0.18) * Math.PI);
                clickScaleX = 1.0 + 0.08 * sq;
                clickScaleY = 1.0 - 0.10 * sq;
            }
            else
            {
                double st = Math.Sin(((p - 0.18) / 0.82) * Math.PI);
                clickScaleX = 1.0 - 0.05 * st;
                clickScaleY = 1.0 + 0.07 * st;
            }
        }

        // 4. 松手落地弹性缓冲
        double landScaleX = 1.0;
        double landScaleY = 1.0;
        double dtLand = t - _landStartSec;
        if (dtLand >= 0 && dtLand < 0.24)
        {
            double p = dtLand / 0.24;
            double sq = Math.Sin(p * Math.PI) * (1.0 - p * 0.4);
            landScaleX = 1.0 + 0.09 * sq;
            landScaleY = 1.0 - 0.11 * sq;
        }

        // 5. 双击/切换形态翻转动画
        double flipScaleX = 1.0;
        double dtFlip = t - _flipStartSec;
        if (dtFlip >= 0 && dtFlip < 0.32)
        {
            double p = dtFlip / 0.32;
            if (p < 0.5)
            {
                flipScaleX = Math.Max(0.06, 1.0 - (p / 0.5) * 0.94);
            }
            else
            {
                if (!_flipSwappedSkin)
                {
                    _flipSwappedSkin = true;
                    _config.Pet.Skin = _pendingSkinAfterFlip;
                    ApplyPetVisualSettings(saveConfig: true);
                }
                double k = (p - 0.5) / 0.5;
                flipScaleX = 0.06 + 0.94 * (1.0 - Math.Pow(1.0 - k, 2.2)) + 0.06 * Math.Sin(k * Math.PI);
            }
        }
        else if (!_flipSwappedSkin && _flipStartSec >= 0)
        {
            _flipSwappedSkin = true;
            _config.Pet.Skin = _pendingSkinAfterFlip;
            ApplyPetVisualSettings(saveConfig: true);
        }

        PetAnimTranslate.Y = idleY + patrolHopY + clickHopY;
        PetAnimScale.ScaleX = idleScaleX * patrolScaleX * clickScaleX * landScaleX * flipScaleX;
        PetAnimScale.ScaleY = idleScaleY * patrolScaleY * clickScaleY * landScaleY;
        PetAnimRotate.Angle = _isDragging ? _dragSwayAngle : (patrolTilt + _dragSwayAngle);

        PetGlowEffect.Opacity = _isHovered || _isDragging ? 0.44 : 0.18;
        PetGlowEffect.BlurRadius = _isHovered || _isDragging ? 15 : 9;
    }

    private void TriggerHop()
    {
        _hopStartSec = _animClock.Elapsed.TotalSeconds;
    }

    private void TriggerLandingBounce()
    {
        _landStartSec = _animClock.Elapsed.TotalSeconds;
    }

    private void StartSkinFlip(string targetSkin, bool playSound)
    {
        _pendingSkinAfterFlip = targetSkin;
        _flipSwappedSkin = false;
        _flipStartSec = _animClock.Elapsed.TotalSeconds;
        TriggerHop();
        if (playSound)
        {
            _soundPlayer.PlayFlip(_config.Pet.SoundEnabled);
        }
    }

    private void ShowSpeechBubble(string text, int durationMs = 3400)
    {
        SpeechText.Text = text;
        SpeechBubble.Opacity = 1.0;
        BubbleTranslate.Y = 0;
        _isBubbleVisible = true;

        _bubbleHideTimer?.Stop();
        _bubbleHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(durationMs)
        };
        _bubbleHideTimer.Tick += (_, _) =>
        {
            _bubbleHideTimer?.Stop();
            SpeechBubble.Opacity = 0;
            BubbleTranslate.Y = 6;
            _isBubbleVisible = false;
        };
        _bubbleHideTimer.Start();
    }

    private string PickFromPool(string poolKey, string[] lines)
    {
        if (lines.Length == 0) return string.Empty;
        if (lines.Length == 1) return lines[0];

        int idx = _rng.Next(lines.Length);
        if (_lastLineIdxByPool.TryGetValue(poolKey, out int lastIdx) && idx == lastIdx)
        {
            idx = (idx + 1 + _rng.Next(lines.Length - 1)) % lines.Length;
        }
        _lastLineIdxByPool[poolKey] = idx;
        return lines[idx];
    }

    private void ArmRailCalibration()
    {
        _armedCalibration = true;
        ShowSpeechBubble("直接把我拖到对话框上沿松手，我就记住这条线。", 4200);
    }

    private void OnPetMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!NativeMethods.GetCursorPos(out _dragStartCursorPx)) return;
        _lastDragCursorX = _dragStartCursorPx.X;
        _dragStartRailPos = _railPos;
        _dragStartRailOffsetY = _config.Pet.RailOffsetY;
        _dragStartFallbackBottom = _config.Pet.FallbackRailBottom;
        _dragStartWinLeft = Left;
        _dragStartWinTop = Top;
        _isPointerDown = true;
        _isDragging = false;
        _isCalibratingRail = _armedCalibration || (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        _dragLongBubbleShown = false;
        PetSpriteContainer.CaptureMouse();
        e.Handled = true;
    }

    private void OnPetMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPointerDown) return;
        if (!NativeMethods.GetCursorPos(out var curPt)) return;

        double dx = (curPt.X - _dragStartCursorPx.X) / _currentScaleX;
        double dy = (curPt.Y - _dragStartCursorPx.Y) / _currentScaleY;
        double stepDx = (curPt.X - _lastDragCursorX) / _currentScaleX;
        _lastDragCursorX = curPt.X;

        double moveDist = _isCalibratingRail ? Math.Sqrt(dx * dx + dy * dy) : Math.Abs(dx);
        if (!_isDragging && moveDist >= 5.0)
        {
            _isDragging = true;
            _hopMoving = false;
            _hopsRemainingInBurst = 0;
            _dragStartedSec = _animClock.Elapsed.TotalSeconds;
            _soundPlayer.PlayPickup(_config.Pet.SoundEnabled);

            if (!_isCalibratingRail)
            {
                ShowSpeechBubble(PickFromPool("drag_start", IsBlankSkin() ? BlankDragStartLines : SwordDragStartLines), 2800);
            }
        }

        if (_isDragging && _hasTargetBounds)
        {
            // 按拖动横向速度驱动毛绒挂件式轻摆
            _dragSwayAngle = Math.Clamp(_dragSwayAngle * 0.72 + Math.Clamp(-stepDx * 0.85, -10.5, 10.5) * 0.28, -11.0, 11.0);

            if (_isCalibratingRail)
            {
                // 校准模式：允许一次性放准对话框上沿位置
                Left = _dragStartWinLeft + dx;
                Top = _dragStartWinTop + dy;
            }
            else if (_railUsableSpan > 1.0)
            {
                // 常规拖动：严格锁在对话框上沿水平轨道内左右移动
                _railPos = Math.Clamp(_dragStartRailPos + dx / _railUsableSpan, 0.0, 1.0);
                ApplyWindowPositionFromTargetBounds();
            }
        }
    }

    private void OnPetMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown) return;
        _isPointerDown = false;
        PetSpriteContainer.ReleaseMouseCapture();

        if (_isDragging)
        {
            _isDragging = false;
            bool wasCalibrating = _isCalibratingRail;
            _isCalibratingRail = false;
            _armedCalibration = false;

            if (wasCalibrating && _hasTargetBounds)
            {
                SaveCalibratedRailFromCurrentWindow();
                ApplyWindowPositionFromTargetBounds();
                TriggerLandingBounce();
                _soundPlayer.PlayDrop(_config.Pet.SoundEnabled);
                ShowSpeechBubble("记住了，以后就稳稳待在这条线上。", 3000);
            }
            else
            {
                _config.Pet.RailPos = Math.Round(_railPos, 4);
                _nextHopSec = _animClock.Elapsed.TotalSeconds + 7.5;
                _config.Save(_rootDir);
                TriggerLandingBounce();
                _soundPlayer.PlayDrop(_config.Pet.SoundEnabled);
                ShowSpeechBubble(PickFromPool("drag_drop", IsBlankSkin() ? BlankDragDropLines : SwordDragDropLines), 3000);
            }

            e.Handled = true;
            return;
        }

        _isCalibratingRail = false;

        // 单击轻跳并说一句自然台词；双击静默切换形态
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastClickMs <= 340)
        {
            _lastClickMs = 0;
            string nextSkin = IsBlankSkin() ? SkinSword : SkinBlank;
            StartSkinFlip(nextSkin, playSound: true);
        }
        else
        {
            _lastClickMs = nowMs;
            TriggerHop();
            _soundPlayer.PlayTap(_config.Pet.SoundEnabled);
            ShowSpeechBubble(PickFromPool("click", IsBlankSkin() ? BlankClickLines : SwordClickLines), 3400);
        }

        e.Handled = true;
    }

    private void SaveCalibratedRailFromCurrentWindow()
    {
        double petSize = _config.Pet.Size;
        double spriteSideInset = (Width - petSize) * 0.5;
        double spriteBottomInset = 6.0;
        double visualInsetX = GetSpriteHorizontalInset(petSize);
        double extraHalfW = Math.Clamp(_config.Pet.RailExtraWidth, -160.0, 320.0) * 0.5;

        double spriteLeft = Left + spriteSideInset;
        double spriteCenterX = spriteLeft + petSize * 0.5;
        double spriteBottom = Top + Height - spriteBottomInset;

        bool hasComposer;
        double cLeft, cRight, cTop;
        lock (_composerLock)
        {
            hasComposer = _hasComposerBounds && _composerRight - _composerLeft >= 160;
            cLeft = _composerLeft;
            cRight = _composerRight;
            cTop = _composerTop;
        }

        if (hasComposer)
        {
            _config.Pet.RailOffsetY = Math.Round(Math.Clamp(spriteBottom - (cTop + 6.0), -220.0, 220.0), 1);
            double minL = (cLeft - extraHalfW) - visualInsetX - 2.0;
            double maxL = Math.Max(minL, (cRight + extraHalfW) - petSize + visualInsetX + 2.0);
            double span = maxL - minL;
            _railPos = span > 1.0 ? Math.Clamp((spriteLeft - minL) / span, 0.0, 1.0) : 0.5;
        }
        else
        {
            double winW = Math.Max(320, _lastWinRight - _lastWinLeft);
            _config.Pet.FallbackRailCenterRatio = Math.Round(Math.Clamp((spriteCenterX - _lastWinLeft) / winW, 0.15, 0.85), 4);
            _config.Pet.FallbackRailBottom = Math.Round(Math.Clamp(_lastWinBottom - (spriteBottom - 6.0), 36.0, 360.0), 1);
            _config.Pet.RailOffsetY = 0.0;
            _railPos = 0.5;
        }

        _config.Pet.RailPos = Math.Round(_railPos, 4);
        _config.Save(_rootDir);
    }

    private void OnPetMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_petContextMenu is null) return;
        SyncMenuChecks();
        _petContextMenu.PlacementTarget = PetSpriteContainer;
        _petContextMenu.IsOpen = true;
        e.Handled = true;
    }

    private void OnPetMouseEnter(object sender, MouseEventArgs e) => _isHovered = true;
    private void OnPetMouseLeave(object sender, MouseEventArgs e) => _isHovered = false;

    private void OnPetMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        double step = e.Delta > 0 ? 8.0 : -8.0;
        SetPetSize(Math.Clamp(_config.Pet.Size + step, 56, 180));
        e.Handled = true;
    }

    private void SetPetSize(double size)
    {
        _config.Pet.Size = size;
        ApplyPetVisualSettings(saveConfig: true);
        TriggerHop();
    }

    private void TogglePatrol()
    {
        _config.Pet.PatrolEnabled = !_config.Pet.PatrolEnabled;
        if (!_config.Pet.PatrolEnabled)
        {
            _hopMoving = false;
            _hopsRemainingInBurst = 0;
        }
        else
        {
            _nextHopSec = _animClock.Elapsed.TotalSeconds + 1.5;
        }
        SyncMenuChecks();
        _config.Save(_rootDir);
    }

    private void ToggleSound()
    {
        _config.Pet.SoundEnabled = !_config.Pet.SoundEnabled;
        SyncMenuChecks();
        _config.Save(_rootDir);
        if (_config.Pet.SoundEnabled)
        {
            _soundPlayer.PlayTap(enabled: true);
        }
    }

    private void SnapToRailPosition(double pos)
    {
        _hopMoving = false;
        _hopsRemainingInBurst = 0;
        _railPos = Math.Clamp(pos, 0.0, 1.0);
        _nextHopSec = _animClock.Elapsed.TotalSeconds + 7.5;
        _config.Pet.RailPos = Math.Round(_railPos, 4);
        if (_hasTargetBounds)
        {
            ApplyWindowPositionFromTargetBounds();
        }
        _config.Save(_rootDir);
        TriggerLandingBounce();
    }

    private void AdjustRailOffsetY(double delta)
    {
        _config.Pet.RailOffsetY = Math.Round(Math.Clamp(_config.Pet.RailOffsetY + delta, -220.0, 220.0), 1);
        if (_hasTargetBounds)
        {
            ApplyWindowPositionFromTargetBounds();
        }
        _config.Save(_rootDir);
    }

    private void AdjustRailExtraWidth(double delta)
    {
        _config.Pet.RailExtraWidth = Math.Round(Math.Clamp(_config.Pet.RailExtraWidth + delta, -160.0, 320.0), 1);
        if (_hasTargetBounds)
        {
            ApplyWindowPositionFromTargetBounds();
        }
        _config.Save(_rootDir);
    }

    private void ResetRailAlignment()
    {
        _railPos = 0.25;
        _config.Pet.RailPos = 0.25;
        _config.Pet.RailOffsetY = 0.0;
        _config.Pet.RailExtraWidth = 0.0;
        _config.Pet.FallbackRailBottom = 116.0;
        _config.Pet.FallbackRailCenterRatio = 0.50;
        if (_hasTargetBounds)
        {
            ApplyWindowPositionFromTargetBounds();
        }
        _config.Save(_rootDir);
        TriggerHop();
    }

    private void ToggleFlipHorizontal()
    {
        _config.Pet.FlipHorizontal = !_config.Pet.FlipHorizontal;
        ApplyPetVisualSettings(saveConfig: true);
        TriggerHop();
    }

    private void ToggleAutoRandomSwitch()
    {
        _config.Pet.AutoRandomSwitch = !_config.Pet.AutoRandomSwitch;
        SyncMenuChecks();
        _config.Save(_rootDir);
    }

    private void SetUserHidden(bool hidden)
    {
        _userHidden = hidden;
        if (hidden)
        {
            SetPetVisible(false);
        }
        else
        {
            UpdateAnchorAndVisibility();
        }
    }

    private void ExitPet()
    {
        if (_isClosing) return;
        _isClosing = true;
        Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        CompositionTarget.Rendering -= OnAnimationFrame;
        _trackTimer?.Stop();
        _bubbleHideTimer?.Stop();
        _autoSwitchTimer?.Stop();
        _hwndSource?.RemoveHook(WndProc);
        _soundPlayer.Dispose();
        _ensureMaxEvent?.Dispose();
        _ensureMaxEvent = null;

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }
}
