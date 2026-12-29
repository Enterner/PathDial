using System.Windows;
using PathDial.Core;
using PathDial.Windows;

namespace PathDial.Desktop;

public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var demo = e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        var autoStarted = e.Args.Contains(AutoStart.LaunchArgument, StringComparer.OrdinalIgnoreCase);
        instance = new(false, demo ? @"Local\PathDial.Demo" : @"Local\PathDial.Desktop");
        try { ownsInstance = instance.WaitOne(TimeSpan.Zero); }
        catch (AbandonedMutexException) { ownsInstance = true; }
        if (!ownsInstance)
        {
            MessageBox.Show("PathDial 已在运行，可以从系统托盘恢复窗口。", "PathDial");
            Shutdown();
            return;
        }

        var store = new SettingsStore();
        SettingsResult loaded;
        var message = "在「网络与设置」中添加订阅。";
        try
        {
            var import = !demo && !File.Exists(store.CurrentFile) && store.LegacyFile is not null &&
                MessageBox.Show("已找到 VPN++ 的设置。是否导入订阅、应用、网段和偏好？",
                    "PathDial · 首次导入", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            loaded = demo ? new(new(), false, false) : store.Load(import);
            if (loaded.SubscriptionNeedsEntry) message = "订阅无法解密。请在设置中重新填写订阅地址。";
            else if (loaded.Imported) message = "设置已导入。可手动开启代理或应用网段规则。";
            else if (demo) message = "界面演示 · 1,000 个模拟节点";
        }
        catch (Exception error) when (error is PathDialException or IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            MessageBox.Show("PathDial 无法读取或保存配置。请检查设置文件和目录权限。", "PathDial", MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var configuration = loaded.Settings;
        if (!File.Exists(configuration.Mihomo))
        {
            var executable = WindowsPlatform.FindExecutable("mihomo.exe",
                Path.Combine(programFiles, "Clash Verge", "verge-mihomo.exe"));
            if (executable.Length > 0)
                configuration = configuration with { Mihomo = executable };
        }
        if (!File.Exists(configuration.Proxifyre))
        {
            var executable = WindowsPlatform.FindExecutable("ProxiFyre.exe",
                Path.Combine(AppContext.BaseDirectory, "proxifyre", "ProxiFyre.exe"),
                Path.Combine(programFiles, "ProxiFyre", "ProxiFyre.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ProxiFyre", "ProxiFyre.exe"));
            if (executable.Length > 0)
                configuration = configuration with { Proxifyre = executable };
        }

        var viewModel = new ViewModel(store, configuration, message, Dispatcher, demo);
        var startHidden = !demo && autoStarted && configuration.MinimizeToTray;
        MainWindow = new MainWindow(viewModel, demo, startHidden);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
