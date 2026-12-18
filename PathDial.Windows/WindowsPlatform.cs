using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using PathDial.Core;

namespace PathDial.Windows;

public sealed record Adapter(string Name, int Index, bool Online);
internal sealed record Egress(string Name, IReadOnlyList<string> Dns);
internal enum DriverServiceState { Unavailable, NotInstalled, Inactive, Running }

public sealed class WindowsPlatform : ISessionPlatform
{
    private readonly string directory;
    private readonly SubscriptionCache cache;
    private readonly object leaseSync = new();
    private FileStream? lease;
    private int owners;

    public WindowsPlatform(SettingsStore store)
    {
        directory = Path.GetDirectoryName(store.CurrentFile)!;
        cache = store.Cache;
    }

    public static bool Administrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public async ValueTask<IAsyncDisposable> AcquireAsync(string mode, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        lock (leaseSync)
        {
            if (owners == 0)
            {
                CheckLegacyClient();
                try { lease = new FileStream(Path.Combine(directory, "network-session.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { throw new PathDialException("已有 PathDial 接管会话。"); }
            }
            owners++;
        }
        var token = new Lease(this);
        try
        {
            if (mode == EngineMode.ProxiFyre) VerifyProxiFyreOwnership();
            await Task.CompletedTask;
            return token;
        }
        catch
        {
            await token.DisposeAsync();
            throw;
        }
    }

    internal static void CheckLegacyClient()
    {
        var active = Process.GetProcesses();
        try
        {
            if (active.Any(process => process.ProcessName.StartsWith("VPN++", StringComparison.OrdinalIgnoreCase)))
                throw new PathDialException("检测到 VPN++ 正在运行。请从 VPN++ 托盘退出后重试。");
            foreach (var process in active.Where(process => process.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase)))
                if (process.MainWindowTitle.StartsWith("VPN++", StringComparison.OrdinalIgnoreCase))
                    throw new PathDialException("检测到 VPN++ 正在运行。请从 VPN++ 托盘退出后重试。");
        }
        finally { foreach (var process in active) process.Dispose(); }
    }

    internal static void VerifyProxiFyreOwnership()
    {
        if (!Administrator)
            throw new PathDialException("ProxiFyre 透明分流需要管理员权限。");
        var driver = QueryServiceState("ndisrd");
        if (driver != DriverServiceState.Running)
            throw new PathDialException(WinpkFilterDiagnostic(driver));
        var active = Process.GetProcessesByName("ProxiFyre");
        try
        {
            if (active.Length > 0 || ServiceRunning("ProxiFyreService"))
                throw new PathDialException("ProxiFyre 正由其他客户端或系统服务使用。请先结束该会话。");
        }
        finally { foreach (var process in active) process.Dispose(); }
    }

    public static string Diagnostics(string mode)
    {
        var permission = Administrator ? "管理员" : "普通用户";
        var driver = mode switch
        {
            EngineMode.ProxiFyre => WinpkFilterDiagnostic(QueryServiceState("ndisrd")),
            _ => "代理启动应用模式无需驱动。"
        };
        return $"权限：{permission}  ·  {driver}";
    }

    private static string WinpkFilterDiagnostic(DriverServiceState state) => state switch
    {
        DriverServiceState.Running => "WinpkFilter（ndisrd）运行中。",
        DriverServiceState.NotInstalled => "WinpkFilter（ndisrd）未安装。请安装官方 Windows Packet Filter Runtime。",
        DriverServiceState.Inactive => "WinpkFilter（ndisrd）已安装，当前未运行。请检查驱动安装状态。",
        _ => "无法读取 WinpkFilter（ndisrd）的驱动状态。"
    };

    public static bool ServiceRunning(string name) => QueryServiceState(name) == DriverServiceState.Running;

    internal static DriverServiceState QueryServiceState(string name)
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero) return DriverServiceState.Unavailable;
        try
        {
            var service = OpenService(manager, name, 4);
            if (service == IntPtr.Zero)
                return Marshal.GetLastPInvokeError() == 1060 ? DriverServiceState.NotInstalled : DriverServiceState.Unavailable;
            try
            {
                if (!QueryServiceStatus(service, out var status)) return DriverServiceState.Unavailable;
                return status.State == 4 ? DriverServiceState.Running : DriverServiceState.Inactive;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    public static string FindExecutable(string file, params string[] suggested)
    {
        var path = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? [];
        return new[] { Path.Combine(AppContext.BaseDirectory, file) }
            .Concat(suggested).Concat(path.Where(item => item.Length > 0)
                .Select(item => Path.Combine(item.Trim('"'), file)))
            .FirstOrDefault(File.Exists) ?? "";
    }

    public static async Task<IReadOnlyList<Adapter>> PhysicalAdaptersAsync(CancellationToken cancellation)
    {
        var output = await PowerShellAsync(
            "ConvertTo-Json -InputObject @(Get-NetAdapter -Physical -ErrorAction Stop | Sort-Object Name | Select-Object Name,ifIndex) -Compress",
            cancellation);
        using var document = JsonDocument.Parse(output);
        return document.RootElement.EnumerateArray().Select(row =>
        {
            var name = row.GetProperty("Name").GetString()!;
            return new Adapter(name, row.GetProperty("ifIndex").GetInt32(), Online(GetInterface(name)));
        }).ToArray();
    }

    public bool IsOnline(string adapter) => adapter.Length == 0 || Online(GetInterface(adapter));

    internal static NetworkInterface? GetInterface(string name) => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool Online(NetworkInterface? adapter)
    {
        try
        {
            return adapter?.OperationalStatus == OperationalStatus.Up &&
                adapter.GetIPProperties().UnicastAddresses.Any(item => Usable(item.Address));
        }
        catch (NetworkInformationException) { return false; }
    }

    private static bool Usable(IPAddress address) => !IPAddress.IsLoopback(address) &&
        !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
        !address.IsIPv6LinkLocal && !address.IsIPv6Multicast &&
        !(address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes() is [169, 254, _, _]);

    private static Egress? ResolveEgress(string name)
    {
        if (name.Length == 0) return null;
        var adapter = GetInterface(name);
        if (!Online(adapter))
            throw new PathDialException($"固定出口「{name}」离线。");
        var list = adapter!.GetIPProperties().DnsAddresses.Where(Usable)
            .Select(address => address.AddressFamily == AddressFamily.InterNetworkV6 ? $"udp://[{address}]:53" : $"udp://{address}:53")
            .Distinct().ToArray();
        if (list.Length == 0) throw new PathDialException($"网卡「{name}」没有可用 DNS。");
        return new(name, list);
    }

    public Task<IKernel> LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false) =>
        Mihomo.LoadAsync(settings, ResolveEgress(settings.Egress), cancellation, cache: cache, refresh: refresh);

    public async Task<ITakeover> StartAsync(Settings settings, IKernel kernel, CancellationToken cancellation)
    {
        CheckLegacyClient();
        var mihomo = (Mihomo)kernel;
        var apps = settings.ActiveApps.Where(app => app.Selected).ToArray();
        if (settings.Mode != EngineMode.ProxiFyre && apps.Length == 0)
            throw new PathDialException("请先选择要代理的应用。");
        bool LinkReady() => mihomo.Alive && IsOnline(settings.Egress);
        ITakeover result = settings.Mode switch
        {
            EngineMode.ProxiFyre => new ProxiFyreEngine(settings.Proxifyre, settings.Mihomo, mihomo),
            EngineMode.Launch => new LaunchEngine(mihomo, LinkReady, settings.Mihomo),
            _ => throw new PathDialException("分流引擎无效。")
        };
        try
        {
            await result.UpdateProfilesAsync(settings.ActiveApps, cancellation);
            return result;
        }
        catch
        {
            await result.DisposeAsync();
            throw;
        }
    }

    internal static async Task<string> PowerShellAsync(string command, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var token in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; " + command })
            start.ArgumentList.Add(token);
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
            {
                var message = (await error).Trim();
                throw new PathDialException(message.Length > 0 ? message : $"Windows 命令失败 ({process.ExitCode})。");
            }
            return (await output).Trim();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            cancellation.ThrowIfCancellationRequested();
            throw new PathDialException("Windows 网络命令超时。");
        }
    }

    private sealed class Lease(WindowsPlatform platform) : IAsyncDisposable
    {
        private bool disposed;
        public ValueTask DisposeAsync()
        {
            lock (platform.leaseSync)
            {
                if (disposed) return ValueTask.CompletedTask;
                disposed = true;
                if (--platform.owners == 0)
                {
                    platform.lease?.Dispose();
                    platform.lease = null;
                }
            }
            return ValueTask.CompletedTask;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Type, State, Accepted, Win32, Specific, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatus(IntPtr service, out Status status);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr service);
}
