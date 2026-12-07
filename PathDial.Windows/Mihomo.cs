using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using PathDial.Core;
using SerializerBuilder = YamlDotNet.Serialization.SerializerBuilder;

namespace PathDial.Windows;

internal sealed class Mihomo : IKernel
{
    private readonly string work;
    private readonly Process process;
    private readonly WindowsJob job;
    private readonly HttpClient client;
    private readonly HttpClient probeClient;
    private readonly Uri probeTarget;
    private readonly string selector = "/proxies/" + Uri.EscapeDataString(Subscriptions.Group);
    private int disposed;

    public IReadOnlyList<Node> Nodes { get; private set; } = [];
    public bool Alive => Volatile.Read(ref disposed) == 0 && !process.HasExited;
    internal int Port { get; }
    internal int Pid => process.Id;
    internal string User { get; }
    internal string Password { get; }

    private Mihomo(string work, Process process, WindowsJob job, int port, int api, string secret, string user,
        string password, Uri? probeTarget)
    {
        this.work = work;
        this.process = process;
        this.job = job;
        Port = port;
        User = user;
        Password = password;
        client = new(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new($"http://127.0.0.1:{api}"),
            Timeout = TimeSpan.FromSeconds(2)
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        probeClient = new(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = client.BaseAddress, Timeout = TimeSpan.FromSeconds(7)
        };
        probeClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        this.probeTarget = probeTarget ?? new("https://cp.cloudflare.com/generate_204");
    }

    internal static async Task<IKernel> LoadAsync(Settings settings, Egress? egress, CancellationToken cancellation,
        Uri? probeTarget = null)
    {
        if (!File.Exists(settings.Mihomo)) throw new PathDialException("请在网络与设置中指定 Mihomo 内核。");
        var source = settings.Subscription ?? throw new PathDialException("请先导入订阅。");
        var work = Directory.CreateTempSubdirectory("pathdial-core-").FullName;
        Mihomo? instance = null;
        try
        {
            var content = egress is null || !source.Remote
                ? await Subscriptions.ReadAsync(source, null, cancellation)
                : await DownloadBoundAsync(settings.Mihomo, source, egress, cancellation);
            var root = source.Remote ? null : Path.GetDirectoryName(Path.GetFullPath(source.Value));
            var (proxies, providers) = await Subscriptions.ParseAsync(content, work, root,
                egress?.Name ?? "", cancellation);
            var (port, api) = Ports();
            var secret = RandomNumberGenerator.GetHexString(64);
            var user = settings.Mode == EngineMode.ProxiFyre ? "pathdial" : "";
            var password = user.Length == 0 ? "" : RandomNumberGenerator.GetHexString(32);
            var programs = new List<string> { Environment.ProcessPath! };
            if (settings.Mode == EngineMode.ProxiFyre && File.Exists(settings.Proxifyre))
                programs.Add(Path.GetFullPath(settings.Proxifyre));
            var configuration = MakeBaseConfig(port, programs, Subscriptions.Group, egress);
            configuration["external-controller"] = $"127.0.0.1:{api}";
            configuration["secret"] = secret;
            configuration["proxies"] = proxies;
            configuration["proxy-providers"] = providers;
            var group = new Dictionary<string, object>
            {
                ["name"] = Subscriptions.Group,
                ["type"] = "select",
                ["proxies"] = new[] { "REJECT" }.Concat(proxies.Select(proxy => (string)proxy["name"])).ToArray()
            };
            if (providers.Count > 0) group["use"] = providers.Keys.ToArray();
            configuration["proxy-groups"] = new[] { group };
            configuration["sniffer"] = new Dictionary<string, object>
            {
                ["enable"] = true, ["force-dns-mapping"] = true, ["parse-pure-ip"] = true,
                ["override-destination"] = true,
                ["sniff"] = new Dictionary<string, object>
                {
                    ["HTTP"] = new { ports = new object[] { 80, "8080-8880" } },
                    ["TLS"] = new { ports = new[] { 443, 8443 } },
                    ["QUIC"] = new { ports = new[] { 443, 8443 } }
                }
            };
            if (user.Length > 0)
            {
                configuration["authentication"] = new[] { user + ":" + password };
                configuration["skip-auth-prefixes"] = Array.Empty<string>();
            }
            var (process, job) = Launch(settings.Mihomo, work, configuration);
            instance = new Mihomo(work, process, job, port, api, secret, user, password, probeTarget);
            await instance.WaitForNodesAsync(cancellation);
            return instance;
        }
        catch
        {
            if (instance is not null) await instance.DisposeAsync();
            else await DeleteWorkAsync(work);
            throw;
        }
    }

    private static async Task<byte[]> DownloadBoundAsync(string executable, Subscription source, Egress egress,
        CancellationToken cancellation)
    {
        var work = Directory.CreateTempSubdirectory("pathdial-download-").FullName;
        try
        {
            var (port, _) = Ports();
            var (process, job) = Launch(executable, work,
                MakeBaseConfig(port, [Environment.ProcessPath!], "DIRECT", egress));
            using (process)
            using (job)
            {
                try
                {
                    for (var attempt = 0; attempt < 40 && !process.HasExited; attempt++)
                    {
                        var ready = false;
                        try
                        {
                            using var socket = new TcpClient();
                            await socket.ConnectAsync(IPAddress.Loopback, port, cancellation);
                            ready = true;
                        }
                        catch (SocketException) { }
                        if (ready) return await Subscriptions.ReadAsync(source, port, cancellation);
                        await Task.Delay(100, cancellation);
                    }
                    throw new PathDialException("无法启动绑定网卡的订阅下载代理。");
                }
                finally
                {
                    await job.StopAsync();
                    if (!process.HasExited) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
                }
            }
        }
        finally { await DeleteWorkAsync(work); }
    }

    private static Dictionary<string, object> MakeBaseConfig(int port, IEnumerable<string> programs, string target, Egress? egress)
    {
        if (programs.Any(path => path.IndexOfAny([',', '\r', '\n']) >= 0))
            throw new PathDialException("程序路径含有 Mihomo 路由无法处理的字符。");
        var configuration = new Dictionary<string, object>
        {
            ["mixed-port"] = port, ["allow-lan"] = false, ["bind-address"] = "127.0.0.1",
            ["mode"] = "rule", ["find-process-mode"] = "always", ["ipv6"] = true,
            ["log-level"] = "silent", ["tun"] = new { enable = false },
            ["rules"] = programs.Select(path => $"PROCESS-PATH,{path},{target}").Append("MATCH,REJECT").ToArray()
        };
        if (egress is not null)
        {
            configuration["interface-name"] = egress.Name;
            configuration["dns"] = new Dictionary<string, object>
            {
                ["enable"] = true, ["ipv6"] = true, ["use-system-hosts"] = false,
                ["default-nameserver"] = egress.Dns, ["nameserver"] = egress.Dns,
                ["proxy-server-nameserver"] = egress.Dns, ["direct-nameserver"] = egress.Dns
            };
        }
        return configuration;
    }

    private static (Process, WindowsJob) Launch(string executable, string work, Dictionary<string, object> configuration)
    {
        try
        {
            var config = Path.Combine(work, "config.yaml");
            var yaml = new SerializerBuilder()
                .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.HyphenatedNamingConvention.Instance)
                .Build().Serialize(configuration);
            File.WriteAllText(config, yaml);
            var job = new WindowsJob();
            try { return (job.Start(executable, $"\"{executable}\" -d \"{work}\" -f \"{config}\"", work, null, 0x08000000), job); }
            catch { job.Dispose(); throw; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new PathDialException("Mihomo 无法启动。请检查内核文件和当前权限。");
        }
    }

    private static (int, int) Ports()
    {
        using var inbound = new TcpListener(IPAddress.Loopback, 0);
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        inbound.Start();
        controller.Start();
        return (((IPEndPoint)inbound.LocalEndpoint).Port, ((IPEndPoint)controller.LocalEndpoint).Port);
    }

    private async Task WaitForNodesAsync(CancellationToken cancellation)
    {
        var until = Stopwatch.StartNew();
        while (Alive && until.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var group = await ApiAsync(HttpMethod.Get, selector, null, cancellation);
                var direct = (await ApiAsync(HttpMethod.Get, "/proxies", null, cancellation)).GetProperty("proxies");
                var providers = (await ApiAsync(HttpMethod.Get, "/providers/proxies", null, cancellation)).GetProperty("providers");
                var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
                foreach (var provider in providers.EnumerateObject())
                    foreach (var item in provider.Value.GetProperty("proxies").EnumerateArray())
                    {
                        var name = item.GetProperty("name").GetString()!;
                        nodes.TryAdd(name, new(name, item.GetProperty("type").GetString() ?? "", provider.Name));
                    }
                foreach (var item in direct.EnumerateObject())
                    if (!nodes.ContainsKey(item.Name))
                        nodes.Add(item.Name, new(item.Name, item.Value.GetProperty("type").GetString() ?? ""));
                Nodes = group.GetProperty("all").EnumerateArray().Select(item => item.GetString()!)
                    .Distinct(StringComparer.Ordinal)
                    .Where(name => !Subscriptions.BuiltIns.Contains(name))
                    .Select(name => nodes.GetValueOrDefault(name, new(name, "")))
                    .Where(node => node.Protocol.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() is
                        not ("direct" or "reject" or "rejectdrop" or "pass" or "compatible" or "dns" or "rematch"))
                    .ToArray();
                if (Nodes.Count > 0) return;
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized)
            { throw new PathDialException("Mihomo 控制端口冲突，请重试。"); }
            catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException ||
                error is OperationCanceledException && !cancellation.IsCancellationRequested) { }
            await Task.Delay(200, cancellation);
        }
        throw new PathDialException("Mihomo 未能加载节点。请检查内核、订阅格式和代理集合。");
    }

    public async Task SelectAsync(string node, bool resetConnections, CancellationToken cancellation)
    {
        if (node != "REJECT" && !Nodes.Any(item => item.Name == node))
            throw new PathDialException("请选择可用节点。");
        await ApiAsync(HttpMethod.Put, selector, new { name = node }, cancellation);
        var group = await ApiAsync(HttpMethod.Get, selector, null, cancellation);
        if (group.GetProperty("now").GetString() != node)
            throw new PathDialException("Mihomo 未确认节点切换。");
        if (resetConnections) await ApiAsync(HttpMethod.Delete, "/connections", null, cancellation);
    }

    public async Task<Traffic> TrafficAsync(CancellationToken cancellation)
    {
        var data = await ApiAsync(HttpMethod.Get, "/connections", null, cancellation);
        var count = data.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.GetArrayLength() : 0;
        return new(count, data.GetProperty("uploadTotal").GetInt64(), data.GetProperty("downloadTotal").GetInt64());
    }

    public async Task<int?> ProbeAsync(Node node, CancellationToken cancellation)
    {
        var query = "?url=" + Uri.EscapeDataString(probeTarget.AbsoluteUri) + "&timeout=5000";
        var path = "/proxies/" + Uri.EscapeDataString(node.Name) + "/delay";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            JsonElement result;
            try { result = await ApiAsync(HttpMethod.Get, path + query, null, timeout.Token, probeClient); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound && node.Provider is not null)
            {
                var provider = Uri.EscapeDataString(node.Provider);
                var name = Uri.EscapeDataString(node.Name);
                result = await ApiAsync(HttpMethod.Get, $"/providers/proxies/{provider}/{name}/healthcheck" + query,
                    null, timeout.Token, probeClient);
            }
            return result.TryGetProperty("delay", out var value) && value.TryGetInt32(out var delay) && delay > 0
                ? delay : null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested) { return null; }
    }

    private async Task<JsonElement> ApiAsync(HttpMethod method, string route, object? body,
        CancellationToken cancellation, HttpClient? api = null)
    {
        using var request = new HttpRequestMessage(method, route) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await (api ?? client).SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Mihomo 控制请求失败。", null, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellation);
        if (bytes.Length == 0) return default;
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        client.Dispose();
        probeClient.Dispose();
        try
        {
            await job.StopAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally
        {
            process.Dispose();
            await DeleteWorkAsync(work);
        }
    }

    private static async Task DeleteWorkAsync(string directory)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException) { return; }
            catch (IOException error) when (attempt < 5 && (error.HResult & 0xffff) is 32 or 33)
            {
                // Windows may still hold the Mihomo cache briefly after the process exits.
                await Task.Delay(50 * (attempt + 1));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Mihomo temporary directory cleanup failed (0x{0:X8}).", error.HResult);
                return;
            }
        }
    }
}
