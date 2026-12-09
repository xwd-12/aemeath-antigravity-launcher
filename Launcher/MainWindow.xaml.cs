using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace AemeathLauncher;

public partial class MainWindow : Window
{
    private readonly string _rootDir;
    private readonly LauncherConfig _config;
    private readonly bool _isPreview;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private NativeMethods.RECT _targetMonitorRect;
    private bool _hasTargetMonitorRect;
    private bool _isApplyingMonitorBounds;
    private bool _isRevealed;
    private bool _isFadingOut;
    private bool _isClosing;
    private bool _antigravityReady;

    private DispatcherTimer? _processPollTimer;
    private DispatcherTimer? _hardTimeoutTimer;
    private readonly Stopwatch _bootClock = Stopwatch.StartNew();
    private readonly Stopwatch _fadeClock = new();
    private double _fadeDurationMs = 450;
    private double _lastFadeMaxCheckMs = -1000;

    public MainWindow(string rootDir, LauncherConfig config, bool isPreview)
    {
        _rootDir = rootDir;
        _config = config;
        _isPreview = isPreview;

        InitializeComponent();

        // 硬编码暖暗夜背景，消除 WebView2 初始化期间的任何白屏闪屏
        BootWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 9, 7, 12);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        // 启用 WS_EX_LAYERED 并预设 Alpha = 0，确保收到前端 READY 前窗口完全隐形且无闪烁
        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 0, NativeMethods.LWA_ALPHA);

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        PositionOnCursorMonitor();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DPICHANGED && _hasTargetMonitorRect)
        {
            // 保持 handled = false，允许 WPF 更新自身 DpiScale 与 WebView2 缩放，再重对齐目标显示器物理区域
            int raw = unchecked((int)wParam.ToInt64());
            int newDpiX = raw & 0xFFFF;
            int newDpiY = (raw >> 16) & 0xFFFF;
            double sx = newDpiX > 0 ? newDpiX / 96.0 : 1.0;
            double sy = newDpiY > 0 ? newDpiY / 96.0 : 1.0;
            Dispatcher.InvokeAsync(
                () => ApplyTargetMonitorBounds(sx, sy, includeSetWindowPos: true),
                DispatcherPriority.Send);
        }

        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_hasTargetMonitorRect)
        {
            ApplyTargetMonitorBounds(newDpi.DpiScaleX, newDpi.DpiScaleY, includeSetWindowPos: true);
        }
    }

    private void PositionOnCursorMonitor()
    {
        if (!NativeMethods.GetCursorPos(out var cursorPt))
        {
            cursorPt = new NativeMethods.POINT { X = 0, Y = 0 };
        }

        IntPtr hMonitor = NativeMethods.MonitorFromPoint(cursorPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };

        if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
        {
            _targetMonitorRect = info.rcMonitor;
            _hasTargetMonitorRect = true;

            var (scaleX, scaleY) = GetMonitorDpiScale(hMonitor);
            ApplyTargetMonitorBounds(scaleX, scaleY, includeSetWindowPos: true);
        }
    }

    private (double ScaleX, double ScaleY) GetMonitorDpiScale(IntPtr hMonitor)
    {
        try
        {
            if (NativeMethods.GetDpiForMonitor(
                    hMonitor,
                    NativeMethods.MonitorDpiType.MDT_EFFECTIVE_DPI,
                    out uint dpiX,
                    out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch
        {
            // 回退到 PresentationSource 或默认 96 DPI
        }

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var m = source.CompositionTarget.TransformToDevice;
            if (m.M11 > 0 && m.M22 > 0)
            {
                return (m.M11, m.M22);
            }
        }

        return (1.0, 1.0);
    }

    private void ApplyTargetMonitorBounds(double scaleX, double scaleY, bool includeSetWindowPos)
    {
        if (!_hasTargetMonitorRect || _isApplyingMonitorBounds) return;
        _isApplyingMonitorBounds = true;
        try
        {
            Left = _targetMonitorRect.Left / scaleX;
            Top = _targetMonitorRect.Top / scaleY;
            Width = _targetMonitorRect.Width / scaleX;
            Height = _targetMonitorRect.Height / scaleY;

            if (includeSetWindowPos && _hwnd != IntPtr.Zero)
            {
                if (!NativeMethods.GetWindowRect(_hwnd, out var currentRect) ||
                    currentRect.Left != _targetMonitorRect.Left ||
                    currentRect.Top != _targetMonitorRect.Top ||
                    currentRect.Width != _targetMonitorRect.Width ||
                    currentRect.Height != _targetMonitorRect.Height)
                {
                    // 不传 SWP_SHOWWINDOW，避免在 Show() 完成前提前显窗；直接以物理像素铺满目标显示器
                    NativeMethods.SetWindowPos(
                        _hwnd,
                        NativeMethods.HWND_TOPMOST,
                        _targetMonitorRect.Left,
                        _targetMonitorRect.Top,
                        _targetMonitorRect.Width,
                        _targetMonitorRect.Height,
                        NativeMethods.SWP_NOACTIVATE);
                }
            }
        }
        finally
        {
            _isApplyingMonitorBounds = false;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            StartHardTimeoutGuard();

            if (!_isPreview)
            {
                StartAntigravityReadyPolling();
            }
            else
            {
                _antigravityReady = true;
            }

            await InitializeWebViewAsync();
        }
        catch
        {
            // 缺少 WebView2 Runtime 或初始化异常时兜底退出，避免崩溃或残留全屏遮罩
            TriggerFadeOut(120, activateTarget: true);
        }
    }

    private async Task InitializeWebViewAsync()
    {
        string userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AemeathAntigravityLauncher",
            "WebView2");

        var envOptions = new CoreWebView2EnvironmentOptions(
            "--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling");

        CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, envOptions);
        await BootWebView.EnsureCoreWebView2Async(env);

        CoreWebView2 core = BootWebView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = _isPreview;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;

        string webDir = Path.Combine(_rootDir, "web");
        string assetsDir = Path.Combine(_rootDir, "assets");
        Directory.CreateDirectory(assetsDir);

        core.SetVirtualHostNameToFolderMapping(
            "aemeath.local",
            webDir,
            CoreWebView2HostResourceAccessKind.Allow);

        core.SetVirtualHostNameToFolderMapping(
            "aemeath-assets.local",
            assetsDir,
            CoreWebView2HostResourceAccessKind.Allow);

        string initScript =
            $"window.__LAUNCHER_CONFIG__ = {_config.ToJson()};" +
            $"window.__PREVIEW_MODE__ = {(_isPreview ? "true" : "false")};";
        await core.AddScriptToExecuteOnDocumentCreatedAsync(initScript);

        core.WebMessageReceived += OnWebMessageReceived;
        core.Navigate("https://aemeath.local/index.html");
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? raw;
        try
        {
            raw = e.TryGetWebMessageAsString();
        }
        catch
        {
            raw = e.WebMessageAsJson;
        }
        if (string.IsNullOrEmpty(raw)) return;

        if (raw == "READY")
        {
            RevealWindow();
            if (_antigravityReady)
            {
                NotifyWebReady();
            }
            return;
        }

        if (raw == "SKIP")
        {
            TriggerFadeOut(180, activateTarget: true);
            return;
        }

        if (raw.StartsWith("FADE_OUT", StringComparison.Ordinal))
        {
            double durationMs = 450;
            if (raw.Contains(':'))
            {
                string[] parts = raw.Split(':', 2);
                if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                    double.IsFinite(parsed))
                {
                    durationMs = Math.Clamp(parsed, 120, 1500);
                }
            }
            TriggerFadeOut(durationMs, activateTarget: true);
            return;
        }

        // 支持 JSON 消息格式 { "type": "FADE_OUT", "durationMs": 450 }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("type", out var typeProp))
            {
                string? msgType = typeProp.GetString();
                if (msgType == "FADE_OUT")
                {
                    double dur = doc.RootElement.TryGetProperty("durationMs", out var d) &&
                                 d.TryGetDouble(out double parsedDur) &&
                                 double.IsFinite(parsedDur)
                        ? parsedDur
                        : 450;
                    TriggerFadeOut(Math.Clamp(dur, 120, 1500), activateTarget: true);
                }
            }
        }
        catch
        {
            // 忽略非 JSON 消息
        }
    }

    private void RevealWindow()
    {
        if (_isRevealed || _isFadingOut || _isClosing || _hwnd == IntPtr.Zero) return;
        _isRevealed = true;
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 255, NativeMethods.LWA_ALPHA);
        AntigravityProcessManager.BringToFront(_hwnd);
        Activate();
        Focus();
        BootWebView.Focus();
        Keyboard.Focus(BootWebView);
    }

    private double GetSafeMaxWaitSeconds() =>
        double.IsFinite(_config.MaxWaitSeconds)
            ? Math.Clamp(_config.MaxWaitSeconds, 3.0, 60.0)
            : 9.0;

    private void StartHardTimeoutGuard()
    {
        double hardTimeoutSeconds = GetSafeMaxWaitSeconds() + 4.0;

        _hardTimeoutTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _hardTimeoutTimer.Tick += (_, _) =>
        {
            if (_isClosing)
            {
                _hardTimeoutTimer?.Stop();
                return;
            }

            double elapsedSeconds = _bootClock.Elapsed.TotalSeconds;
            if (!_isRevealed && elapsedSeconds >= 6.0)
            {
                // 若 6 秒内仍未收到前端 READY，说明 WebView2/页面异常，直接退出避免隐身全屏窗截留输入
                TriggerFadeOut(120, activateTarget: true);
                return;
            }

            if (elapsedSeconds >= hardTimeoutSeconds)
            {
                if (!_isFadingOut)
                {
                    TriggerFadeOut(250, activateTarget: true);
                }
                else if (_fadeClock.Elapsed.TotalMilliseconds >= _fadeDurationMs + 1000)
                {
                    ForceCloseWindow();
                }
            }
        };
        _hardTimeoutTimer.Start();
    }

    private void StartAntigravityReadyPolling()
    {
        double maxWait = GetSafeMaxWaitSeconds();

        _processPollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _processPollTimer.Tick += (_, _) =>
        {
            if (_isFadingOut || _isClosing)
            {
                _processPollTimer?.Stop();
                return;
            }

            bool timedOut = _bootClock.Elapsed.TotalSeconds >= maxWait;
            List<IntPtr> targetHandles = AntigravityProcessManager.FindAllMainWindowHandles();

            if (targetHandles.Count > 0 && _config.MaximizeOnLaunch)
            {
                foreach (IntPtr hWnd in targetHandles)
                {
                    AntigravityProcessManager.PrepareMaximizedBehindSplash(hWnd, _rootDir);
                }
            }

            if (!_antigravityReady && (targetHandles.Count > 0 || timedOut))
            {
                _antigravityReady = true;
                AntigravityProcessManager.LogLaunchDebug(
                    _rootDir,
                    $"Ready polled: handles={targetHandles.Count} timedOut={timedOut} elapsed={_bootClock.Elapsed.TotalSeconds:F2}s");
                NotifyWebReady();

                // 动画播放期间持续在幕后守护最大化，防止 Electron 加载历史窗口状态后自动弹回小窗口
                if (_config.MaximizeOnLaunch && _processPollTimer is not null)
                {
                    _processPollTimer.Interval = TimeSpan.FromMilliseconds(150);
                }
                else
                {
                    _processPollTimer?.Stop();
                }
            }
        };
        _processPollTimer.Start();
    }

    private void NotifyWebReady()
    {
        if (BootWebView.CoreWebView2 is null) return;
        BootWebView.CoreWebView2.PostWebMessageAsString("ANTIGRAVITY_READY");
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (BootWebView.CoreWebView2 is not null)
            {
                BootWebView.CoreWebView2.PostWebMessageAsString("FORCE_SKIP");
            }
            TriggerFadeOut(180, activateTarget: true);
        }
    }

    private void TriggerFadeOut(double durationMs, bool activateTarget)
    {
        if (_isFadingOut || _isClosing) return;
        _isFadingOut = true;
        _processPollTimer?.Stop();
        _fadeDurationMs = double.IsFinite(durationMs) ? Math.Clamp(durationMs, 120, 1500) : 450;

        if (!_isPreview && activateTarget)
        {
            if (_config.MaximizeOnLaunch)
            {
                AntigravityProcessManager.PrepareAllMaximizedBehindSplash(
                    asyncOnly: false,
                    debugRoot: _rootDir,
                    source: "fade-out");
            }

            IntPtr targetHwnd = AntigravityProcessManager.FindMainWindowHandle();
            AntigravityProcessManager.LogLaunchDebug(
                _rootDir,
                $"TriggerFadeOut: targetHwnd=0x{targetHwnd.ToInt64():X} elapsed={_bootClock.Elapsed.TotalSeconds:F2}s");
            if (targetHwnd != IntPtr.Zero)
            {
                AntigravityProcessManager.BringToFront(targetHwnd, maximize: _config.MaximizeOnLaunch, debugRoot: _rootDir);
            }
            if (_config.Pet.Enabled)
            {
                AntigravityProcessManager.TryStartPetCompanion(enforceMaximizeAfterLaunch: _config.MaximizeOnLaunch);
            }
            else if (_config.MaximizeOnLaunch)
            {
                AntigravityProcessManager.SignalPetEnsureMaximize();
            }
        }

        // 若窗口尚未 Reveal（仍处于 LWA_ALPHA=0 隐身状态），直接关闭窗口，防止先显示再淡出导致闪屏
        if (!_isRevealed)
        {
            ForceCloseWindow();
            return;
        }

        // 开启窗口鼠标穿透（WS_EX_TRANSPARENT），淡出期间点击直接穿透到下方的 Antigravity 主界面
        if (_hwnd != IntPtr.Zero)
        {
            int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TRANSPARENT);
        }

        _fadeClock.Restart();
        CompositionTarget.Rendering += OnFadeRendering;
    }

    private void OnFadeRendering(object? sender, EventArgs e)
    {
        double progress = Math.Clamp(_fadeClock.Elapsed.TotalMilliseconds / _fadeDurationMs, 0.0, 1.0);
        // 平滑余弦缓出，让窗口如晨雾般均匀散开
        double eased = 0.5 - 0.5 * Math.Cos(Math.PI * progress);
        byte alpha = (byte)Math.Round(255.0 * (1.0 - eased));

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, alpha, NativeMethods.LWA_ALPHA);
        }

        if (!_isPreview && _config.MaximizeOnLaunch)
        {
            double fadeMs = _fadeClock.Elapsed.TotalMilliseconds;
            if (fadeMs - _lastFadeMaxCheckMs >= 120.0)
            {
                _lastFadeMaxCheckMs = fadeMs;
                AntigravityProcessManager.PrepareAllMaximizedBehindSplash(
                    asyncOnly: true,
                    debugRoot: _rootDir,
                    source: "fade-tick");
            }
        }

        if (progress >= 1.0)
        {
            if (!_isPreview && _config.MaximizeOnLaunch)
            {
                AntigravityProcessManager.PrepareAllMaximizedBehindSplash(
                    asyncOnly: false,
                    debugRoot: _rootDir,
                    source: "fade-end");
                AntigravityProcessManager.SignalPetEnsureMaximize();
            }
            ForceCloseWindow();
        }
    }

    private void ForceCloseWindow()
    {
        if (_isClosing) return;
        _isClosing = true;
        _processPollTimer?.Stop();
        _hardTimeoutTimer?.Stop();
        CompositionTarget.Rendering -= OnFadeRendering;
        Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _processPollTimer?.Stop();
        _hardTimeoutTimer?.Stop();
        CompositionTarget.Rendering -= OnFadeRendering;
        _hwndSource?.RemoveHook(WndProc);
        if (BootWebView.CoreWebView2 is not null)
        {
            BootWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        }
    }
}
