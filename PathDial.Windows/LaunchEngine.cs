using System.Buffers.Binary;
using System.Collections;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using PathDial.Core;

namespace PathDial.Windows;

internal sealed class LaunchEngine : ITakeover
{
    private readonly Mihomo upstream;
    private readonly LocalRelay relay;
    private readonly Func<bool> online;
    private readonly HashSet<string> forbidden;
    private readonly Dictionary<string, WindowsJob> jobs = new(ProcessCatalog.Paths);
    private readonly Dictionary<string, int> ports = new(ProcessCatalog.Paths);
    private readonly List<string> failures = [];
    private readonly object sync = new();
    private bool launched;

    internal LaunchEngine(Mihomo upstream, Func<bool> online, string kernelPath)
    {
        this.upstream = upstream;
        this.online = online;
        forbidden = new([Environment.ProcessPath!, Path.GetFullPath(kernelPath)], ProcessCatalog.Paths);
        relay = new LocalRelay(IPAddress.Loopback, ServeAsync);
    }

    public async Task<EngineStatus> UpdateAsync(IReadOnlyList<AppProfile> apps, CancellationToken cancellation)
    {
        if (!launched)
        {
            var profiles = ProcessCatalog.Validate(apps, forbidden);
            var existing = ProcessCatalog.Snapshot().Select(process => process.Path).ToHashSet(ProcessCatalog.Paths);
            foreach (var profile in profiles)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    if (existing.Contains(profile.Path))
                        throw new PathDialException("应用已运行。请完全退出后重试。");
                    Start(profile);
                }
                catch (PathDialException error) { failures.Add($"{profile.Name}：{error.Message}"); }
                catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
                { failures.Add($"{profile.Name}：Windows 无法启动应用。"); }
            }
            await Task.Delay(350, cancellation);
            foreach (var profile in profiles)
                if (jobs.TryGetValue(profile.Path, out var job) && job.Active == 0)
                    failures.Add($"{profile.Name}：启动后已退出。");
            launched = true;
            if (jobs.Values.All(job => job.Active == 0))
                throw new PathDialException(failures.Count > 0 ? string.Join(" ", failures) : "没有可启动的应用。");
        }

        lock (sync)
            return new(jobs.ToDictionary(item => item.Key, item => item.Value.Active, ProcessCatalog.Paths),
                failures.Count == 0 ? "代理启动 · TCP" : string.Join(" ", failures));
    }

    private void Start(AppProfile app)
    {
        var root = Path.GetDirectoryName(app.Path)!;
        var working = app.Directory.Length > 0 ? app.Directory : root;
        if (!Directory.Exists(working)) throw new PathDialException("工作目录不存在。");
        var port = relay.EndPoint.Port;
        var server = $"http://127.0.0.1:{port}";
        var command = $"\"{app.Path}\" {app.Arguments}";
        if (app.Method == "chromium" || app.Method == "auto" && (app.Chromium || LooksLikeChromium(root)))
            command += $" --proxy-server={server} --proxy-bypass-list=localhost;127.0.0.1;[::1]";
        var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(item => (string)item.Key, item => (string)item.Value!, StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) environment[key] = server;
        environment["NO_PROXY"] = "localhost,127.0.0.1,::1";
        var job = new WindowsJob();
        try
        {
            lock (sync)
            {
                ports[app.Path] = upstream.PortFor(app);
                jobs.Add(app.Path, job);
                try { using var child = job.Start(app.Path, command, working, environment, IsConsole(app.Path) ? 0x10u : 0); }
                catch { jobs.Remove(app.Path); throw; }
            }
        }
        catch { job.Dispose(); throw; }
    }

    private static bool LooksLikeChromium(string root) => File.Exists(Path.Combine(root, "resources", "app.asar")) ||
        new[] { root }.Concat(Directory.EnumerateDirectories(root)).Any(directory =>
            File.Exists(Path.Combine(directory, "chrome_elf.dll")) || File.Exists(Path.Combine(directory, "msedge_elf.dll")));

    private static bool IsConsole(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length < 64 || reader.ReadUInt16() != 0x5a4d) return false;
        reader.BaseStream.Position = 60;
        var offset = reader.ReadUInt32();
        if (offset + 94L > reader.BaseStream.Length) return false;
        reader.BaseStream.Position = offset;
        if (reader.ReadUInt32() != 0x4550) return false;
        reader.BaseStream.Position = offset + 92;
        return reader.ReadUInt16() == 3;
    }

    private async Task ServeAsync(TcpClient client, IPEndPoint listener, CancellationToken cancellation)
    {
        if (!online() || client.Client.RemoteEndPoint is not IPEndPoint peer) return;
        var pid = FindClientPid(peer, listener);
        if (pid <= 0) return;
        int port;
        lock (sync)
        {
            var path = jobs.FirstOrDefault(pair => pair.Value.Contains(pid)).Key;
            if (path is null || !ports.TryGetValue(path, out port)) return;
        }
        using var upstreamClient = new TcpClient();
        await upstreamClient.ConnectAsync(IPAddress.Loopback, port, cancellation);
        await LocalRelay.PipeAsync(client, upstreamClient, online, cancellation);
    }

    private static int FindClientPid(IPEndPoint peer, IPEndPoint listener)
    {
        var bytes = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref bytes, false, 2, 5, 0);
        for (var attempt = 0; attempt < 3 && bytes > 0; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                if (GetExtendedTcpTable(buffer, ref bytes, false, 2, 5, 0) != 0) continue;
                var count = Marshal.ReadInt32(buffer);
                for (var row = 0; row < count; row++)
                {
                    var offset = 4 + row * 24;
                    if (Marshal.ReadInt32(buffer, offset + 4) == 0x0100007f &&
                        Marshal.ReadInt32(buffer, offset + 12) == 0x0100007f &&
                        BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(buffer, offset + 8)) == peer.Port &&
                        BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(buffer, offset + 16)) == listener.Port)
                        return Marshal.ReadInt32(buffer, offset + 20);
                }
                return 0;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return 0;
    }

    public async ValueTask DisposeAsync()
    {
        try { await relay.DisposeAsync(); }
        finally
        {
            WindowsJob[] launchedJobs;
            lock (sync)
            {
                launchedJobs = jobs.Values.ToArray();
                jobs.Clear();
            }
            await Task.WhenAll(launchedJobs.Select(job => job.StopAsync()));
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, int reserved);
}
