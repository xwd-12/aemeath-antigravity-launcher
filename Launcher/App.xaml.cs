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
                if (passThroughArgs.Length > 0)
                {
                    string? exe = AntigravityProcessManager.FindExecutablePath(cfg, root);
                    if (!string.IsNullOrEmpty(exe))
                    {
                        AntigravityProcessManager.LaunchWithArguments(exe, passThroughArgs);
                    }
                }
                else
                {
                    IntPtr runningHwnd = AntigravityProcessManager.FindMainWindowHandle();
                    if (runningHwnd != IntPtr.Zero)
                    {
                        AntigravityProcessManager.BringToFront(runningHwnd, maximize: cfg.MaximizeOnLaunch);
                    }
                }

                if (cfg.Pet.Enabled)
                {
                    AntigravityProcessManager.TryStartPetCompanion();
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
            // 单实例检测：如果 Antigravity 已在运行，有参数则直接透传拉起新窗口（不再抢回旧窗口焦点），无参数则置顶激活
            IntPtr existingHwnd = AntigravityProcessManager.FindMainWindowHandle();
            if (existingHwnd != IntPtr.Zero)
            {
                if (config.Pet.Enabled)
                {
                    AntigravityProcessManager.TryStartPetCompanion();
                }

                if (passThroughArgs.Length > 0)
                {
                    string? exe = AntigravityProcessManager.FindExecutablePath(config, rootDir);
                    if (!string.IsNullOrEmpty(exe) &&
                        AntigravityProcessManager.LaunchWithArguments(exe, passThroughArgs))
                    {
                        Shutdown(0);
                        return;
                    }
                }

                AntigravityProcessManager.BringToFront(existingHwnd, maximize: config.MaximizeOnLaunch);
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

            // 后台拉起 Antigravity，与开机动画并行冷启动
            if (!AntigravityProcessManager.LaunchWithArguments(exePath, passThroughArgs, maximize: config.MaximizeOnLaunch))
            {
                Shutdown(1);
                return;
            }
        }

        var mainWindow = new MainWindow(rootDir, config, isPreview);
        MainWindow = mainWindow;
        mainWindow.Show();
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
