using System.Windows;
using System.Diagnostics;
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
        if (e.Args.Length >= 1 && string.Equals(e.Args[0], "--proxy", StringComparison.OrdinalIgnoreCase))
        {
            var url = ProxyLink.Read();
            if (url is not null) { Console.WriteLine(url); Shutdown(0); }
            else Shutdown(1);
            return;
        }
        if (e.Args.Length >= 1 && string.Equals(e.Args[0], "--run", StringComparison.OrdinalIgnoreCase))
        {
            Shutdown(ProxyLink.RunWithProxy(e.Args[1..]));
            return;
        }
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--snapshot", StringComparison.OrdinalIgnoreCase))
        {
            try { SnapshotPreview.Run(e.Args[1]); Shutdown(0); }
            catch (Exception error) { Console.Error.WriteLine(error); Shutdown(1); }
            return;
        }
        if (WindowsUpdate.IsInstalled && e.Args is ["--migrate-startup" or "--remove-startup"])
        {
            try
            {
                var previous = AutoStart.Target();
                var here = string.Equals(previous, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
                if (e.Args[0] == "--remove-startup" && here) AutoStart.SetEnabled(false);
                if (e.Args[0] == "--migrate-startup" && !here && WindowsUpdate.VersionOf(previous) != null)
                    AutoStart.SetEnabled(true);
                Shutdown();
            }
            catch (Exception error)
            {
                Trace.TraceWarning("PathDial startup task: {0}", error.Message);
                Shutdown(1);
            }
            return;
        }
        var demo = e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        var autoStarted = e.Args.Contains(AutoStart.LaunchArgument, StringComparer.OrdinalIgnoreCase);
        instance = new(false, demo ? @"Local\PathDial.Demo" : @"Local\PathDial.Desktop");
        var current = Environment.ProcessPath!;
        var version = WindowsUpdate.VersionOf(current);
        var updated = e.Args is ["--updated", _];
        if (!Acquire(TimeSpan.Zero))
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
        // A saved path to a bundled kernel follows the installation. Keep custom kernels unchanged.
        var oldKernelDir = Path.GetDirectoryName(configuration.Mihomo);
        var moveKernel = WindowsUpdate.IsInstalled && !string.IsNullOrEmpty(oldKernelDir) &&
            Path.GetFileName(configuration.Mihomo).Equals("mihomo.exe", StringComparison.OrdinalIgnoreCase) &&
            WindowsUpdate.VersionOf(Path.Combine(oldKernelDir, "PathDial.exe")) != null;
        if (moveKernel || !File.Exists(configuration.Mihomo))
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

        ThemeManager.Apply(configuration.Theme);
        var viewModel = new ViewModel(store, configuration, message, Dispatcher, demo);
        var startHidden = !demo && autoStarted && configuration.MinimizeToTray;
        MainWindow = new MainWindow(viewModel, demo, startHidden);
        MainWindow.Show();
        if (updated && WindowsUpdate.IsInstalled && version != null)
            UpdateInstalledVersion(current, version);
        if (updated && Guid.TryParseExact(e.Args[1], "N", out _) &&
            EventWaitHandle.TryOpenExisting(@"Local\PathDial.Ready." + e.Args[1], out var signal))
        {
            using (signal) signal.Set();
        }
    }

    private static void UpdateInstalledVersion(string current, Version version)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PathDial.Windows_is1", writable: true);
            if (key?.GetValue("InstallLocation") is string location &&
                string.Equals(Path.Combine(location, "PathDial.exe"), current, StringComparison.OrdinalIgnoreCase))
                key.SetValue("DisplayVersion", version.ToString());
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Trace.TraceWarning("无法更新已安装版本号：{0}", e.Message);
        }
    }

    private bool Acquire(TimeSpan timeout)
    {
        try { ownsInstance = instance!.WaitOne(timeout); }
        catch (AbandonedMutexException) { ownsInstance = true; }
        return ownsInstance;
    }

    private void ReleaseInstance()
    {
        if (ownsInstance) instance!.ReleaseMutex();
        ownsInstance = false;
    }

    internal void FinishUpdate(PreparedUpdate update)
    {
        try
        {
            if (!update.InstallAndLaunch(ReleaseInstance))
                MessageBox.Show("新版启动时间较长，已保留备份。请检查托盘中的 PathDial。", "PathDial");
        }
        catch (Exception error)
        {
            ReleaseInstance();
            MessageBox.Show("更新未完成，请检查原目录及备份。\n" + error.Message, "PathDial");
            try { Process.Start(new ProcessStartInfo(update.Target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(update.Target)! }); }
            catch (Exception restart) { MessageBox.Show("请手动打开原版：" + restart.Message, "PathDial"); }
        }
        finally { update.Dispose(); Shutdown(); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
