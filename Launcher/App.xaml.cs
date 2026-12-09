using System.Windows;

namespace AemeathLauncher;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\AemeathAntigravityLauncher_SingleInstance";
    private const string PetInstanceMutexName = @"Local\AemeathAntigravityLauncher_PetCompanion";
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isPetMode = e.Args.Any(a => string.Equals(a, "--pet", StringComparison.OrdinalIgnoreCase));
        bool isPetTest = e.Args.Any(a => string.Equals(a, "--pet-test", StringComparison.OrdinalIgnoreCase));
        bool isEnsureMax = e.Args.Any(a => string.Equals(a, "--ensure-max", StringComparison.OrdinalIgnoreCase));
        if (isPetMode || isPetTest)
        {
            RunPetCompanionMode(standaloneTest: isPetTest, enforceMaximizeAfterLaunch: isEnsureMax);
            return;
        }

        bool isPreview = e.Args.Any(a => string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase));
        string[] passThroughArgs = e.Args
            .Where(a => !string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;

            if (!isPreview)
            {
                string root = LauncherConfig.ResolveProjectRoot();
                LauncherConfig cfg = LauncherConfig.Load(root);
                if (passThroughArgs.Length > 0 && HasNonDiagnosticLaunchArgs(passThroughArgs))
                {
                    string? exe = AntigravityProcessManager.FindExecutablePath(cfg, root);
                    if (!string.IsNullOrEmpty(exe))
                    {
                        AntigravityProcessManager.LaunchWithArguments(exe, passThroughArgs, maximize: cfg.MaximizeOnLaunch);
                    }
                }
                else
                {
                    IntPtr runningHwnd = AntigravityProcessManager.FindMainWindowHandle();
                    if (runningHwnd != IntPtr.Zero)
                    {
                        AntigravityProcessManager.BringToFront(runningHwnd, maximize: cfg.MaximizeOnLaunch, debugRoot: root);
                    }
                }

                if (cfg.Pet.Enabled)
                {
                    AntigravityProcessManager.TryStartPetCompanion(enforceMaximizeAfterLaunch: cfg.MaximizeOnLaunch);
                }
            }

            Shutdown(0);
            return;
        }

        _ownsMutex = true;

        string rootDir = LauncherConfig.ResolveProjectRoot();
        LauncherConfig config = LauncherConfig.Load(rootDir);

        if (!isPreview)
        {
            // 单实例检测：如果 Antigravity 已在运行，仅透传文件/目录等实质参数；若只有 --remote-debugging-port 等常规快捷方式参数则直接最大化置顶
            IntPtr existingHwnd = AntigravityProcessManager.FindMainWindowHandle();
            if (existingHwnd != IntPtr.Zero)
            {
                if (config.Pet.Enabled)
                {
                    AntigravityProcessManager.TryStartPetCompanion(enforceMaximizeAfterLaunch: config.MaximizeOnLaunch);
                }

                if (passThroughArgs.Length > 0 && HasNonDiagnosticLaunchArgs(passThroughArgs))
                {
                    string? exe = AntigravityProcessManager.FindExecutablePath(config, rootDir);
                    if (!string.IsNullOrEmpty(exe) &&
                        AntigravityProcessManager.LaunchWithArguments(exe, passThroughArgs, maximize: config.MaximizeOnLaunch))
                    {
                        Shutdown(0);
                        return;
                    }
                }

                AntigravityProcessManager.BringToFront(existingHwnd, maximize: config.MaximizeOnLaunch, debugRoot: rootDir);
                Shutdown(0);
                return;
            }

            string? exePath = AntigravityProcessManager.FindExecutablePath(config, rootDir)
                ?? AntigravityProcessManager.PromptUserForExecutable(config, rootDir);

            if (string.IsNullOrEmpty(exePath))
            {
                Shutdown(1);
                return;
            }

            string[] coldLaunchArgs = EnsureAccessibilityLaunchArg(passThroughArgs);

            AntigravityProcessManager.ResetLaunchDebugLog(rootDir);
            AntigravityProcessManager.LogLaunchDebug(
                rootDir,
                $"Cold start: exe='{exePath}' args='{string.Join(" ", coldLaunchArgs)}' maxOnLaunch={config.MaximizeOnLaunch}");

            // 后台拉起 Antigravity，与开机动画并行冷启动（附带 Chromium 官方无障碍开关以便小宠实时贴合对话框）
            if (!AntigravityProcessManager.LaunchWithArguments(exePath, coldLaunchArgs, maximize: config.MaximizeOnLaunch))
            {
                Shutdown(1);
                return;
            }

            if (config.MaximizeOnLaunch)
            {
                AntigravityProcessManager.SignalPetEnsureMaximize();
            }
        }

        var mainWindow = new MainWindow(rootDir, config, isPreview);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private static string[] EnsureAccessibilityLaunchArg(string[] args)
    {
        if (args.Any(a => a.StartsWith("--force-renderer-accessibility", StringComparison.OrdinalIgnoreCase)))
        {
            return args;
        }

        var list = new List<string>(args.Length + 1);
        list.AddRange(args);
        list.Add("--force-renderer-accessibility");
        return list.ToArray();
    }

    private static bool HasNonDiagnosticLaunchArgs(string[] args)
    {
        foreach (string arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            if (arg.StartsWith("--remote-debugging-port", StringComparison.OrdinalIgnoreCase)) continue;
            if (arg.StartsWith("--force-renderer-accessibility", StringComparison.OrdinalIgnoreCase)) continue;
            return true;
        }
        return false;
    }

    private void RunPetCompanionMode(bool standaloneTest, bool enforceMaximizeAfterLaunch)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, PetInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        _ownsMutex = true;

        string rootDir = LauncherConfig.ResolveProjectRoot();
        LauncherConfig config = LauncherConfig.Load(rootDir);

        var petWindow = new PetWindow(rootDir, config, standaloneTest, enforceMaximizeAfterLaunch);
        MainWindow = petWindow;
        petWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch
                {
                    // 忽略跨线程或已释放状态
                }
                _ownsMutex = false;
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }
}
