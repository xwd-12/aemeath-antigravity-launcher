using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace AemeathLauncher;

internal static class AntigravityProcessManager
{
    public const string EnsureMaxEventName = @"Local\AemeathAntigravityLauncher_EnsureMax";

    public static EventWaitHandle? OpenOrCreateEnsureMaxEvent()
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, EnsureMaxEventName);
        }
        catch
        {
            return null;
        }
    }

    public static void SignalPetEnsureMaximize()
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.AutoReset, EnsureMaxEventName);
            ev.Set();
        }
        catch
        {
            // 忽略跨进程事件信号异常
        }
    }

    public static void ResetLaunchDebugLog(string rootDir)
    {
        try
        {
            string path = Path.Combine(rootDir, "launch_debug.txt");
            File.WriteAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] === Launch start ==={Environment.NewLine}");
        }
        catch
        {
            // 忽略调试日志异常
        }
    }

    public static void LogLaunchDebug(string? rootDir, string message)
    {
        if (string.IsNullOrWhiteSpace(rootDir)) return;
        try
        {
            string path = Path.Combine(rootDir, "launch_debug.txt");
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 忽略调试日志异常
        }
    }
    public static string? FindExecutablePath(LauncherConfig config, string rootDir)
    {
        if (!string.IsNullOrWhiteSpace(config.AntigravityPath) && File.Exists(config.AntigravityPath))
        {
            return config.AntigravityPath;
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        string[] candidates =
        [
            Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "antigravity", "Antigravity.exe"),
            Path.Combine(programFiles, "Antigravity", "Antigravity.exe"),
            Path.Combine(programFilesX86, "Antigravity", "Antigravity.exe"),
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path))
            {
                config.AntigravityPath = path;
                TrySaveConfig(config, rootDir);
                return path;
            }
        }

        // 检查注册表 App Paths（依次探测 HKCU / HKLM 与 WOW6432Node）
        string[] appPathSubKeys =
        [
            @"Software\Microsoft\Windows\CurrentVersion\App Paths\Antigravity.exe",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\Antigravity.exe"
        ];
        RegistryKey[] registryRoots = [Registry.CurrentUser, Registry.LocalMachine];

        foreach (RegistryKey root in registryRoots)
        {
            foreach (string subKey in appPathSubKeys)
            {
                try
                {
                    using RegistryKey? key = root.OpenSubKey(subKey);
                    if (key?.GetValue(null) is string rawRegPath)
                    {
                        string regPath = Environment.ExpandEnvironmentVariables(rawRegPath).Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                        {
                            config.AntigravityPath = regPath;
                            TrySaveConfig(config, rootDir);
                            return regPath;
                        }
                    }
                }
                catch
                {
                    // 忽略注册表访问异常
                }
            }
        }

        return null;
    }

    public static string? PromptUserForExecutable(LauncherConfig config, string rootDir)
    {
        var dialog = new OpenFileDialog
        {
            Title = "请选择 Antigravity.exe 主程序路径",
            Filter = "Antigravity 主程序 (Antigravity.exe)|Antigravity.exe|可执行文件 (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true && File.Exists(dialog.FileName))
        {
            config.AntigravityPath = dialog.FileName;
            TrySaveConfig(config, rootDir);
            return dialog.FileName;
        }

        return null;
    }

    private static void TrySaveConfig(LauncherConfig config, string rootDir)
    {
        try
        {
            config.Save(rootDir);
        }
        catch
        {
            // 忽略配置保存异常，避免因目录只读导致启动器崩溃
        }
    }

    public static List<IntPtr> FindAllMainWindowHandles()
    {
        var results = new List<IntPtr>();
        HashSet<uint> antigravityPids = GetAntigravityProcessIds();
        if (antigravityPids.Count == 0)
        {
            return results;
        }

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (!antigravityPids.Contains(pid))
            {
                return true;
            }

            if (!NativeMethods.IsWindowVisible(hWnd))
            {
                return true;
            }

            // 排除拥有 Owner 的附属弹窗/浮层，避免误中子弹窗
            if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
            {
                return true;
            }

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            {
                return true;
            }

            // 最小化窗口在 Windows 下位于 (-32000, -32000) 且尺寸约 160x28，不能按尺寸过滤
            if (!NativeMethods.IsIconic(hWnd))
            {
                if (!NativeMethods.GetWindowRect(hWnd, out var rect) || rect.Width < 320 || rect.Height < 220)
                {
                    return true;
                }
            }

            int titleLen = NativeMethods.GetWindowTextLength(hWnd);
            bool hasTitle = false;
            if (titleLen > 0)
            {
                var sb = new StringBuilder(titleLen + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                hasTitle = !string.IsNullOrWhiteSpace(sb.ToString());
            }

            if (!hasTitle)
            {
                int style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);
                if ((style & NativeMethods.WS_MAXIMIZEBOX) == 0)
                {
                    return true;
                }

                var cls = new StringBuilder(64);
                NativeMethods.GetClassName(hWnd, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), "Chrome_WidgetWin_1", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            results.Add(hWnd);
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public static IntPtr FindMainWindowHandle()
    {
        List<IntPtr> handles = FindAllMainWindowHandles();
        return handles.Count > 0 ? handles[0] : IntPtr.Zero;
    }

    public static HashSet<uint> GetAntigravityProcessIds()
    {
        var pids = new HashSet<uint>();
        int currentPid = Environment.ProcessId;
        foreach (Process proc in Process.GetProcessesByName("Antigravity"))
        {
            try
            {
                if (proc.Id != currentPid)
                {
                    pids.Add((uint)proc.Id);
                }
            }
            finally
            {
                proc.Dispose();
            }
        }
        return pids;
    }

    public static IntPtr FindActiveMainWindowHandle(out bool hasAnyAntigravityProcess, out bool isAntigravityForeground)
    {
        HashSet<uint> pids = GetAntigravityProcessIds();
        hasAnyAntigravityProcess = pids.Count > 0;
        isAntigravityForeground = false;

        if (pids.Count == 0)
        {
            return IntPtr.Zero;
        }

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPid);
            if (pids.Contains(fgPid))
            {
                isAntigravityForeground = true;
                // 如果前台窗口本身就是主窗口，优先绑定它
                if (NativeMethods.IsWindowVisible(fgHwnd) &&
                    NativeMethods.GetWindow(fgHwnd, NativeMethods.GW_OWNER) == IntPtr.Zero &&
                    (NativeMethods.GetWindowLong(fgHwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) == 0 &&
                    !NativeMethods.IsIconic(fgHwnd) &&
                    NativeMethods.GetWindowRect(fgHwnd, out var fgRect) &&
                    fgRect.Width >= 320 && fgRect.Height >= 220)
                {
                    return fgHwnd;
                }
            }
        }

        return FindMainWindowHandle();
    }

    public static void TryStartPetCompanion(bool enforceMaximizeAfterLaunch = false)
    {
        if (enforceMaximizeAfterLaunch)
        {
            // 先置位跨进程事件：即使旧的 --pet 伴侣进程尚未退出，也能立刻接力触发最大化守护
            SignalPetEnsureMaximize();
        }

        try
        {
            string? selfExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe))
            {
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = selfExe,
                WorkingDirectory = Path.GetDirectoryName(selfExe) ?? Environment.CurrentDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("--pet");
            if (enforceMaximizeAfterLaunch)
            {
                psi.ArgumentList.Add("--ensure-max");
            }
            using Process? _ = Process.Start(psi);
        }
        catch
        {
            // 忽略拉起伴侣小宠物失败，不影响主程序启动
        }
    }

    public static bool LaunchWithArguments(string exePath, IEnumerable<string> args, bool maximize = false)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                WindowStyle = maximize ? ProcessWindowStyle.Maximized : ProcessWindowStyle.Normal
            };

            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using Process? proc = Process.Start(psi);
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWindowEffectivelyMaximized(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || NativeMethods.IsIconic(hWnd)) return false;

        if (!NativeMethods.IsZoomed(hWnd))
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(hWnd, out var rect))
        {
            return true;
        }

        IntPtr hMonitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var mi = new NativeMethods.MONITORINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (NativeMethods.GetMonitorInfo(hMonitor, ref mi))
        {
            int workW = mi.rcWork.Width;
            int workH = mi.rcWork.Height;
            if (workW > 0 && workH > 0)
            {
                return rect.Width >= workW - 24 && rect.Height >= workH - 24;
            }
        }

        return true;
    }

    public static void EnsureMaximized(IntPtr hWnd, bool asyncOnly = false, string? debugRoot = null, string? source = null)
    {
        if (hWnd == IntPtr.Zero) return;
        if (IsWindowEffectivelyMaximized(hWnd)) return;

        bool wasIconic = NativeMethods.IsIconic(hWnd);
        bool wasZoomed = NativeMethods.IsZoomed(hWnd);
        NativeMethods.GetWindowRect(hWnd, out var beforeRect);
        int style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);

        if (wasIconic)
        {
            if (asyncOnly)
            {
                NativeMethods.ShowWindowAsync(hWnd, NativeMethods.SW_RESTORE);
            }
            else
            {
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
            }
        }

        if (asyncOnly)
        {
            NativeMethods.ShowWindowAsync(hWnd, NativeMethods.SW_SHOWMAXIMIZED);
            NativeMethods.PostMessage(hWnd, NativeMethods.WM_SYSCOMMAND, new IntPtr(NativeMethods.SC_MAXIMIZE), IntPtr.Zero);
        }
        else
        {
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOWMAXIMIZED);
            if (!NativeMethods.IsZoomed(hWnd))
            {
                NativeMethods.PostMessage(hWnd, NativeMethods.WM_SYSCOMMAND, new IntPtr(NativeMethods.SC_MAXIMIZE), IntPtr.Zero);
            }
        }

        if (!string.IsNullOrWhiteSpace(debugRoot))
        {
            NativeMethods.GetWindowRect(hWnd, out var afterRect);
            LogLaunchDebug(
                debugRoot,
                $"EnsureMaximized[{source ?? "unknown"}] hwnd=0x{hWnd.ToInt64():X} async={asyncOnly} style=0x{style:X8} " +
                $"before=[{beforeRect.Left},{beforeRect.Top},{beforeRect.Right},{beforeRect.Bottom}](z={wasZoomed},i={wasIconic}) " +
                $"after=[{afterRect.Left},{afterRect.Top},{afterRect.Right},{afterRect.Bottom}](z={NativeMethods.IsZoomed(hWnd)})");
        }
    }

    public static void PrepareMaximizedBehindSplash(IntPtr hWnd, string? debugRoot = null)
    {
        EnsureMaximized(hWnd, asyncOnly: true, debugRoot: debugRoot, source: "splash-poll");
    }

    public static void PrepareAllMaximizedBehindSplash(bool asyncOnly = true, string? debugRoot = null, string? source = null)
    {
        foreach (IntPtr hWnd in FindAllMainWindowHandles())
        {
            EnsureMaximized(hWnd, asyncOnly: asyncOnly, debugRoot: debugRoot, source: source ?? "prepare-all");
        }
    }

    public static void BringToFront(IntPtr hWnd, bool maximize = false, string? debugRoot = null)
    {
        if (hWnd == IntPtr.Zero) return;

        if (maximize)
        {
            if (!IsWindowEffectivelyMaximized(hWnd))
            {
                EnsureMaximized(hWnd, asyncOnly: false, debugRoot: debugRoot, source: "bring-to-front");
            }
            else
            {
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOW);
            }
        }
        else if (NativeMethods.IsIconic(hWnd))
        {
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
        }
        else
        {
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOW);
        }

        IntPtr fgWnd = NativeMethods.GetForegroundWindow();
        uint fgThread = fgWnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgWnd, out _) : 0;
        uint curThread = NativeMethods.GetCurrentThreadId();

        bool attached = false;
        if (fgThread != 0 && fgThread != curThread)
        {
            attached = NativeMethods.AttachThreadInput(curThread, fgThread, true);
        }

        NativeMethods.SetForegroundWindow(hWnd);

        if (attached)
        {
            NativeMethods.AttachThreadInput(curThread, fgThread, false);
        }
    }
}
