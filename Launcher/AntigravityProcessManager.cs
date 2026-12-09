using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace AemeathLauncher;

internal static class AntigravityProcessManager
{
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

    public static IntPtr FindMainWindowHandle()
    {
        IntPtr found = IntPtr.Zero;
        int currentPid = Environment.ProcessId;

        var antigravityPids = new HashSet<uint>();
        foreach (Process proc in Process.GetProcessesByName("Antigravity"))
        {
            try
            {
                if (proc.Id != currentPid)
                {
                    antigravityPids.Add((uint)proc.Id);
                }
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (antigravityPids.Count == 0)
        {
            return IntPtr.Zero;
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
            if (titleLen <= 0)
            {
                return true;
            }

            var sb = new StringBuilder(titleLen + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            if (string.IsNullOrWhiteSpace(sb.ToString()))
            {
                return true;
            }

            found = hWnd;
            return false;
        }, IntPtr.Zero);

        return found;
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

    public static void TryStartPetCompanion()
    {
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
            using Process? _ = Process.Start(psi);
        }
        catch
        {
            // 忽略拉起伴侣小宠物失败，不影响主程序启动
        }
    }

    public static bool LaunchWithArguments(string exePath, IEnumerable<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
                UseShellExecute = false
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

    public static void PrepareMaximizedBehindSplash(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return;
        if (NativeMethods.IsIconic(hWnd) || !NativeMethods.IsZoomed(hWnd))
        {
            // 使用 ShowWindowAsync 避免阻塞启动器 UI 线程，提前在置顶动画幕后铺满全屏
            NativeMethods.ShowWindowAsync(hWnd, NativeMethods.SW_SHOWMAXIMIZED);
        }
    }

    public static void BringToFront(IntPtr hWnd, bool maximize = false)
    {
        if (hWnd == IntPtr.Zero) return;

        if (maximize)
        {
            if (NativeMethods.IsIconic(hWnd) || !NativeMethods.IsZoomed(hWnd))
            {
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOWMAXIMIZED);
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
