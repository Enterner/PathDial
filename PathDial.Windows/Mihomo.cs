using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    private readonly int apiPort;
    private readonly int sharedPort;
    private readonly string secret;
    private readonly string[] programs;
    private readonly Egress? egress;
    private readonly SubscriptionCache? cache;
    private Uri probeTarget;
    private string activeSubId = "";
    private Dictionary<string, string> prefixToSubId = new(StringComparer.Ordinal);
    private Dictionary<string, string> helperToWire = new(StringComparer.Ordinal);
    private IReadOnlyList<StrategyGroup> configuredGroups = [];
    private readonly string selector = "/proxies/" + Uri.EscapeDataString(Subscriptions.Group);
    private int disposed;
    private record AppRoute(int Port, AppProfile App)
    {
        internal string Bypass => $"pd_direct_{Port}";
        internal string Selector => $"pd_app_{Port}";
    }
    private Dictionary<string, AppRoute> appRoutes = new(ProcessCatalog.Paths);
    private bool routesReady;

    internal int PortFor(AppProfile app) => !app.HasRoute ? Port :
        appRoutes.TryGetValue(app.Path, out var route) ? route.Port :
        throw new PathDialException($"「{app.Name}」的独立代理入口尚未加载。");

    private static Stream RuleData(string name) => typeof(Mihomo).Assembly.GetManifestResourceStream(name)
        ?? throw new PathDialException($"缺少分流规则 {name}");

    private static readonly Lazy<string> DomesticRule = new(() =>
    {
        using var reader = new StreamReader(RuleData("direct.rule"));
        return reader.ReadToEnd().Trim();
    });

    private static Dictionary<string, AppRoute> ConfigureApps(Settings settings, BuiltConfig built,
        int port, int api, int sharedPort, string[] programs, Dictionary<string, AppRoute>? previous = null)
    {
        var result = new Dictionary<string, AppRoute>(ProcessCatalog.Paths);
        var config = built.Config;
        var groups = ((Dictionary<string, object>[])config["proxy-groups"]).ToList();
        var rules = new List<string>();
        var listeners = new List<object>();
        var used = new HashSet<int> { port, api, sharedPort };
        if (sharedPort > 0)
        {
            listeners.Add(new { name = "pd_shared", type = "mixed", listen = "127.0.0.1", port = sharedPort, udp = true });
            rules.Add($"IN-PORT,{sharedPort},{Subscriptions.Group}");
        }
        foreach (var app in settings.ActiveApps.Where(a => a.Selected && a.HasRoute))
        {
            int inbound;
            if (previous != null && previous.TryGetValue(app.Path, out var old)) inbound = old.Port;
            else do { inbound = Ports().Item1; } while (used.Contains(inbound));
            used.Add(inbound);
            var route = new AppRoute(inbound, app);
            result.Add(app.Path, route);
            var selector = new Dictionary<string, object>(groups[0]) { ["name"] = route.Selector };
            if (app.RuleMode)
            {
                if (app.RouteNode is null && app.RouteGroupId.Length == 0)
                {
                    selector.Remove("use");
                    selector["proxies"] = new[] { "REJECT", Subscriptions.Group };
                }
                groups.Add(new() { ["name"] = route.Bypass, ["type"] = "select",
                    ["proxies"] = new[] { "REJECT", "DIRECT" } });
            }
            groups.Add(selector);
            listeners.Add(new { name = route.Selector, type = "mixed", listen = "127.0.0.1", port = inbound, udp = true });
            foreach (var program in programs)
            {
                var source = $"(IN-PORT,{inbound}),(PROCESS-PATH,{program})";
                if (app.RuleMode)
                    rules.Add($"AND,({source},({DomesticRule.Value})),{route.Bypass}");
                rules.Add($"AND,({source}),{route.Selector}");
            }
            rules.Add($"IN-PORT,{inbound},REJECT");
        }
        if (listeners.Count > 0)
        {
            config["listeners"] = listeners;
            config["proxy-groups"] = groups.ToArray();
            config["rules"] = rules.Concat((string[])config["rules"]).ToArray();
        }
        return result;
    }

    public IReadOnlyList<Node> Nodes { get; private set; } = [];
    public IReadOnlyList<Node> AllNodes { get; private set; } = [];
    public IReadOnlyDictionary<string, GroupStatus> GroupStatuses { get; private set; } =
        new Dictionary<string, GroupStatus>();
    public bool SupportsHotReload => true;
    public bool Alive => Volatile.Read(ref disposed) == 0 && !process.HasExited;
    internal int Port { get; }
    internal int Pid => process.Id;
    internal string ConfigPath => Path.Combine(work, "config.yaml");
    internal string User { get; }
    internal string Password { get; }
    public string? ProxyUrl => sharedPort <= 0 ? null :
        User.Length > 0 ? $"http://{User}:{Password}@127.0.0.1:{sharedPort}" : $"http://127.0.0.1:{sharedPort}";

    private Mihomo(string work, Process process, WindowsJob job, int port, int api, int sharedPort, string secret, string user,
        string password, string[] programs, Egress? egress, SubscriptionCache? cache, Uri probeTarget)
    {
        this.work = work;
        this.process = process;
        this.job = job;
        Port = port;
        apiPort = api;
        this.sharedPort = sharedPort;
        this.secret = secret;
        User = user;
        Password = password;
        this.programs = programs;
        this.egress = egress;
        this.cache = cache;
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
        this.probeTarget = probeTarget;
    }

    internal static string PrefixFor(string subId) => $"s_{subId}__";

    internal static async Task<IKernel> LoadAsync(Settings settings, Egress? egress, CancellationToken cancellation,
        Uri? probeTarget = null, SubscriptionCache? cache = null, bool refresh = false)
    {
        if (!File.Exists(settings.Mihomo)) throw new PathDialException("请在网络与设置中指定 Mihomo 内核。");
        if (settings.Subscription is null) throw new PathDialException("请先导入订阅。");
        var work = Directory.CreateTempSubdirectory("pathdial-core-").FullName;
        Mihomo? instance = null;
        try
        {
            var (port, api) = Ports();
            var sharedPort = Ports().Item1;
            while (sharedPort == port || sharedPort == api) sharedPort = Ports().Item1;
            var secret = RandomNumberGenerator.GetHexString(64);
            var user = settings.Mode == EngineMode.ProxiFyre ? "pathdial" : "";
            var password = user.Length == 0 ? "" : RandomNumberGenerator.GetHexString(32);
            var programs = new List<string> { Environment.ProcessPath! };
            if (settings.Mode == EngineMode.ProxiFyre && File.Exists(settings.Proxifyre))
                programs.Add(Path.GetFullPath(settings.Proxifyre));
            var targetProbe = probeTarget ?? new Uri(settings.ProbeUrl);

            var built = await BuildConfigAsync(settings, work, port, api, secret, user, password,
                programs.ToArray(), egress, cache, targetProbe, refresh, cancellation);

            var routes = ConfigureApps(settings, built, port, api, sharedPort, programs.ToArray());
            var (process, job) = Launch(settings.Mihomo, work, built.Config);
            instance = new Mihomo(work, process, job, port, api, sharedPort, secret, user, password,
                programs.ToArray(), egress, cache, targetProbe)
            {
                activeSubId = built.ActiveSubId,
                prefixToSubId = built.PrefixToSubId,
                helperToWire = built.HelperToWire,
                configuredGroups = built.Groups,
                appRoutes = routes
            };
            await instance.WaitForNodesAsync(cancellation);
            await SaveFreshCacheAsync(built, work, cache, cancellation);
            return instance;
        }
        catch
        {
            if (instance is not null) await instance.DisposeAsync();
            else await DeleteWorkAsync(work);
            throw;
        }
    }

    public async Task ReloadAsync(Settings settings, CancellationToken cancellation, bool refresh = false)
    {
        if (settings.Subscription is null) throw new PathDialException("请先导入订阅。");
        var targetProbe = new Uri(settings.ProbeUrl);
        var built = await BuildConfigAsync(settings, work, Port, apiPort, secret, User, Password,
            programs, egress, cache, targetProbe, refresh, cancellation);
        var routes = ConfigureApps(settings, built, Port, apiPort, sharedPort, programs, appRoutes);
        var configPath = WriteConfig(work, built.Config);
        await ApiAsync(HttpMethod.Put, "/configs?force=true", new { path = configPath }, cancellation);
        // A connection keeps its old outbound even after a selector is replaced.
        var prior = appRoutes;
        appRoutes = routes;
        routesReady = false;
        probeTarget = targetProbe;
        activeSubId = built.ActiveSubId;
        prefixToSubId = built.PrefixToSubId;
        helperToWire = built.HelperToWire;
        configuredGroups = built.Groups;
        await WaitForNodesAsync(cancellation);
        if (prior.Count > 0)
            await CloseChainsAsync(prior.Values.SelectMany(r => new[] { r.Selector, r.Bypass }).ToHashSet(), cancellation);
        await SaveFreshCacheAsync(built, work, cache, cancellation);
    }

    private sealed record BuiltConfig(
        Dictionary<string, object> Config,
        string ActiveSubId,
        Dictionary<string, string> PrefixToSubId,
        Dictionary<string, string> HelperToWire,
        IReadOnlyList<StrategyGroup> Groups,
        Subscription? FreshRemoteSource,
        SubscriptionFetch? FreshFetch,
        string[] FreshProviderFiles);

    private static async Task<BuiltConfig> BuildConfigAsync(
        Settings settings, string work, int port, int api, string secret, string user, string password,
        string[] programs, Egress? egress, SubscriptionCache? cache, Uri probeTarget, bool refresh,
        CancellationToken cancellation)
    {
        var profiles = settings.Profiles.ToArray();
        if (profiles.Length == 0) throw new PathDialException("请先导入订阅。");
        var primary = profiles[0];
        var activeSubId = primary.EffectiveId;

        var allProxies = new List<Dictionary<object, object>>();
        var allProviders = new Dictionary<string, object>();
        var prefixToSubId = new Dictionary<string, string>(StringComparer.Ordinal);
        var knownInlineNames = new HashSet<string>(StringComparer.Ordinal);
        var subProviderKeys = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        Subscription? freshRemoteSource = null;
        SubscriptionFetch? freshFetch = null;
        string[] freshProviderFiles = [];

        for (var i = 0; i < profiles.Length; i++)
        {
            var profile = profiles[i];
            var isPrimary = i == 0;
            var source = profile.Source;
            var subId = profile.EffectiveId;
            var namePrefix = PrefixFor(subId);
            var filePrefix = $"sub{i}_";

            SubscriptionSnapshot? saved = null;
            SubscriptionFetch? fetched = null;
            if (source.Remote)
            {
                saved = (!isPrimary || !refresh) ? cache?.Read(source) : null;
                if (saved is not null)
                    fetched = new SubscriptionFetch(saved.Content, saved.Usage);
                else if (isPrimary)
                {
                    fetched = egress is null
                        ? await Subscriptions.FetchAsync(source, null, cancellation)
                        : await DownloadBoundAsync(settings.Mihomo, source, egress, cancellation);
                }
                else continue; // Secondary remote subscription not cached yet; skip without blocking.
            }
            else
            {
                if (!isPrimary && !File.Exists(source.Value)) continue;
                try { fetched = await Subscriptions.FetchAsync(source, null, cancellation); }
                catch when (!isPrimary) { continue; }
            }

            try
            {
                var root = source.Remote ? null : Path.GetDirectoryName(Path.GetFullPath(source.Value));
                var (proxies, providers) = await Subscriptions.ParseAsync(fetched!.Content, work, root,
                    egress?.Name ?? "", cancellation, namePrefix, filePrefix);
                var providerFiles = providers.Values.OfType<Dictionary<object, object>>()
                    .Where(item => item["type"] is "http")
                    .Select(item => (string)item["path"]).ToArray();
                if (saved is not null)
                    foreach (var file in providerFiles)
                    {
                        var unprefixed = file.StartsWith("./" + filePrefix, StringComparison.Ordinal)
                            ? "./" + file[(2 + filePrefix.Length)..] : file;
                        if (saved.Providers.TryGetValue(file, out var bytes) ||
                            saved.Providers.TryGetValue(unprefixed, out bytes))
                            await File.WriteAllBytesAsync(Path.Combine(work, file), bytes, cancellation);
                    }

                prefixToSubId[namePrefix] = subId;
                foreach (var p in proxies)
                {
                    allProxies.Add(p);
                    if (p.TryGetValue("name", out var n) && n is string s) knownInlineNames.Add(s);
                }
                if (providers.Count > 0)
                {
                    if (!subProviderKeys.TryGetValue(subId, out var keys))
                        subProviderKeys[subId] = keys = [];
                    foreach (var (k, v) in providers) { allProviders[k] = v; keys.Add(k); }
                }

                if (isPrimary && source.Remote && saved is null)
                {
                    freshRemoteSource = source;
                    freshFetch = fetched;
                    freshProviderFiles = providerFiles;
                }
            }
            catch when (!isPrimary)
            {
                // Ignore broken secondary subscription so primary always loads.
            }
        }

        var configuration = MakeBaseConfig(port, programs, Subscriptions.Group, egress);
        if (settings.ActiveApps.Any(a => a.Selected && a.RuleMode))
        {
            var providers = new Dictionary<string, object>();
            foreach (var name in new[] { "cn-domain", "cn-ip" })
            {
                var file = name + ".mrs";
                var path = Path.Combine(work, file);
                if (!File.Exists(path))
                {
                    using var data = RuleData(file);
                    using var output = File.Create(path);
                    data.CopyTo(output);
                }
                providers[name] = new { type = "file", behavior = name == "cn-ip" ? "ipcidr" : "domain",
                    format = "mrs", path = "./" + file };
            }
            configuration["rule-providers"] = providers;
        }
        configuration["external-controller"] = $"127.0.0.1:{api}";
        configuration["secret"] = secret;
        configuration["proxies"] = allProxies;
        configuration["proxy-providers"] = allProviders;

        var validGroups = new List<StrategyGroup>();
        var helperGroups = new List<Dictionary<string, object>>();
        var wireToHelper = new Dictionary<string, string>(StringComparer.Ordinal);
        var helperToWire = new Dictionary<string, string>(StringComparer.Ordinal);
        var proxyGroups = new List<Dictionary<string, object>>();

        foreach (var group in settings.ActiveGroups)
        {
            var members = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in group.Members)
            {
                var wire = PrefixFor(member.SubscriptionId) + member.NodeName;
                if (!seen.Add(wire)) continue;
                if (knownInlineNames.Contains(wire))
                {
                    members.Add(wire);
                }
                else if (subProviderKeys.TryGetValue(member.SubscriptionId, out var provKeys) && provKeys.Count > 0)
                {
                    if (!wireToHelper.TryGetValue(wire, out var helperName))
                    {
                        helperName = $"m_{wireToHelper.Count}";
                        wireToHelper[wire] = helperName;
                        helperToWire[helperName] = wire;
                        helperGroups.Add(new Dictionary<string, object>
                        {
                            ["name"] = helperName,
                            ["type"] = "select",
                            ["hidden"] = true,
                            ["use"] = provKeys.ToArray(),
                            ["filter"] = "^" + Regex.Escape(wire) + "$"
                        });
                    }
                    members.Add(helperName);
                }
            }
            if (members.Count == 0) continue;
            validGroups.Add(group);
            var sg = new Dictionary<string, object>
            {
                ["name"] = group.WireName,
                ["type"] = group.Mode,
                ["proxies"] = members.ToArray(),
                ["url"] = probeTarget.AbsoluteUri,
                ["interval"] = Math.Clamp(group.Interval, 15, 600),
                ["lazy"] = false,
                ["timeout"] = 5000
            };
            if (group.Mode == StrategyMode.UrlTest)
                sg["tolerance"] = Math.Clamp(group.Tolerance, 0, 2000);
            else
                sg["max-failed-times"] = 3;
            proxyGroups.Add(sg);
        }

        var mainProxies = new[] { "REJECT" }
            .Concat(validGroups.Select(g => g.WireName))
            .Concat(allProxies.Select(proxy => (string)proxy["name"]))
            .ToArray();
        var mainGroup = new Dictionary<string, object>
        {
            ["name"] = Subscriptions.Group,
            ["type"] = "select",
            ["proxies"] = mainProxies
        };
        if (allProviders.Count > 0) mainGroup["use"] = allProviders.Keys.ToArray();
        var orderedGroups = new List<Dictionary<string, object>> { mainGroup };
        orderedGroups.AddRange(helperGroups);
        orderedGroups.AddRange(proxyGroups);

        configuration["proxy-groups"] = orderedGroups.ToArray();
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

        return new(configuration, activeSubId, prefixToSubId, helperToWire, validGroups, freshRemoteSource, freshFetch, freshProviderFiles);
    }

    private static async Task SaveFreshCacheAsync(BuiltConfig built, string work, SubscriptionCache? cache,
        CancellationToken cancellation)
    {
        if (cache is null || built.FreshRemoteSource is null || built.FreshFetch is null) return;
        var files = new Dictionary<string, byte[]>();
        foreach (var file in built.FreshProviderFiles)
        {
            var path = Path.Combine(work, file);
            if (File.Exists(path)) files[file] = await File.ReadAllBytesAsync(path, cancellation);
        }
        cancellation.ThrowIfCancellationRequested();
        cache.Save(built.FreshRemoteSource, new(built.FreshFetch.Content, files, built.FreshFetch.Usage));
    }

    private static async Task<SubscriptionFetch> DownloadBoundAsync(string executable, Subscription source, Egress egress,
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
                        if (ready) return await Subscriptions.FetchAsync(source, port, cancellation);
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
            ["log-level"] = "silent", ["tun"] = new { enable = false }, ["unified-delay"] = true,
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

    private static string WriteConfig(string work, Dictionary<string, object> configuration)
    {
        var config = Path.Combine(work, "config.yaml");
        var yaml = new SerializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.HyphenatedNamingConvention.Instance)
            .Build().Serialize(configuration);
        File.WriteAllText(config, yaml);
        return config;
    }

    private static (Process, WindowsJob) Launch(string executable, string work, Dictionary<string, object> configuration)
    {
        try
        {
            var config = WriteConfig(work, configuration);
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

    private (string SubId, string DisplayName) Unwrap(string internalName)
    {
        foreach (var (prefix, subId) in prefixToSubId)
            if (internalName.StartsWith(prefix, StringComparison.Ordinal))
                return (subId, internalName[prefix.Length..]);
        return (activeSubId, internalName);
    }

    private Dictionary<string, GroupStatus> ReadGroupStatuses(JsonElement direct)
    {
        var result = new Dictionary<string, GroupStatus>(StringComparer.Ordinal);
        foreach (var group in configuredGroups)
        {
            if (!direct.TryGetProperty(group.WireName, out var entry)) continue;
            var now = entry.TryGetProperty("now", out var nowEl) ? nowEl.GetString() ?? "" : "";
            int? delay = null;
            if (now.Length > 0 && direct.TryGetProperty(now, out var nodeEl))
            {
                delay = LastDelay(nodeEl);
                if (helperToWire.TryGetValue(now, out var mappedWire))
                {
                    var inner = nodeEl.TryGetProperty("now", out var innerEl) ? innerEl.GetString() ?? "" : "";
                    now = inner.Length > 0 ? inner : mappedWire;
                    if (delay is null && direct.TryGetProperty(now, out var innerNodeEl))
                        delay = LastDelay(innerNodeEl);
                }
            }
            var (subId, displayName) = now.Length > 0 ? Unwrap(now) : ("", "");
            if (delay is null) delay = LastDelay(entry);
            result[group.Id] = new GroupStatus(group.Id, subId, displayName, delay);
        }
        return result;
    }

    private static int? LastDelay(JsonElement entry)
    {
        if (!entry.TryGetProperty("history", out var history) || history.ValueKind != JsonValueKind.Array)
            return null;
        int? last = null;
        foreach (var item in history.EnumerateArray())
            if (item.TryGetProperty("delay", out var d) && d.TryGetInt32(out var ms) && ms > 0)
                last = ms;
        return last;
    }

    private async Task WaitForNodesAsync(CancellationToken cancellation)
    {
        var until = Stopwatch.StartNew();
        var groupWireNames = configuredGroups.Select(g => g.WireName).ToHashSet(StringComparer.Ordinal);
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
                        var wire = item.GetProperty("name").GetString()!;
                        var (subId, display) = Unwrap(wire);
                        nodes.TryAdd(wire, new(display, item.GetProperty("type").GetString() ?? "", provider.Name, subId, wire));
                    }
                foreach (var item in direct.EnumerateObject())
                    if (!nodes.ContainsKey(item.Name))
                    {
                        var (subId, display) = Unwrap(item.Name);
                        nodes.Add(item.Name, new(display, item.Value.GetProperty("type").GetString() ?? "", null, subId, item.Name));
                    }
                var all = group.GetProperty("all").EnumerateArray().Select(item => item.GetString()!)
                    .Distinct(StringComparer.Ordinal)
                    .Where(name => !Subscriptions.BuiltIns.Contains(name) && !groupWireNames.Contains(name))
                    .Select(name =>
                    {
                        if (nodes.TryGetValue(name, out var found)) return found;
                        var (subId, display) = Unwrap(name);
                        return new Node(display, "", null, subId, name);
                    })
                    .Where(node => node.Protocol.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() is
                        not ("direct" or "reject" or "rejectdrop" or "pass" or "compatible" or "dns" or "rematch"
                            or "selector" or "fallback" or "urltest" or "loadbalance"))
                    .ToArray();
                var primary = all.Where(node => node.SubscriptionId == activeSubId).ToArray();
                if (primary.Length > 0)
                {
                    AllNodes = all;
                    Nodes = primary;
                    GroupStatuses = ReadGroupStatuses(direct);
                    return;
                }
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized)
            { throw new PathDialException("Mihomo 控制端口冲突，请重试。"); }
            catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException ||
                error is OperationCanceledException && !cancellation.IsCancellationRequested) { }
            await Task.Delay(200, cancellation);
        }
        throw new PathDialException("Mihomo 未能加载节点。请检查内核、订阅格式和代理集合。");
    }

    public async Task<IReadOnlyDictionary<string, GroupStatus>> RefreshGroupsAsync(CancellationToken cancellation)
    {
        if (configuredGroups.Count == 0) return new Dictionary<string, GroupStatus>();
        try
        {
            var direct = (await ApiAsync(HttpMethod.Get, "/proxies", null, cancellation)).GetProperty("proxies");
            var statuses = ReadGroupStatuses(direct);
            GroupStatuses = statuses;
            return statuses;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return GroupStatuses;
        }
    }

    public async Task ResetConnectionsAsync(CancellationToken cancellation)
    {
        try { await ResetGlobalAsync(cancellation); }
        catch (Exception error) when (error is HttpRequestException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested) { }
    }

    private async Task ResetGlobalAsync(CancellationToken cancellation)
    {
        if (appRoutes.Count == 0)
        {
            await ApiAsync(HttpMethod.Delete, "/connections", null, cancellation);
            return;
        }
        await CloseChainsAsync([Subscriptions.Group], cancellation);
    }

    private async Task CloseChainsAsync(HashSet<string> names, CancellationToken cancellation)
    {
        var data = await ApiAsync(HttpMethod.Get, "/connections", null, cancellation);
        if (data.GetProperty("connections") is not { ValueKind: JsonValueKind.Array } connections) return;
        foreach (var connection in connections.EnumerateArray())
        {
            if (!connection.TryGetProperty("chains", out var chain) || chain.ValueKind != JsonValueKind.Array ||
                !chain.EnumerateArray().Any(c => names.Contains(c.GetString() ?? ""))) continue;
            try { await ApiAsync(HttpMethod.Delete, "/connections/" + connection.GetProperty("id").GetString(), null, cancellation); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
        }
    }

    private string AppTarget(AppProfile app)
    {
        if (app.RouteGroupId.Length > 0)
            return GroupStatuses.ContainsKey(app.RouteGroupId) ? "grp_" + app.RouteGroupId : "REJECT";
        if (app.RouteNode is null) return Subscriptions.Group;
        return AllNodes.FirstOrDefault(n => n.SubscriptionId == app.RouteNode?.SubscriptionId &&
            n.Name == app.RouteNode.NodeName)?.WireName ?? "REJECT";
    }

    public async Task SelectAsync(string node, bool resetConnections, CancellationToken cancellation)
    {
        var isGroup = node.StartsWith("grp_", StringComparison.Ordinal) &&
            GroupStatuses.ContainsKey(node[4..]);
        if (node != "REJECT" && !isGroup && !AllNodes.Any(item => item.WireName == node || item.Name == node))
            throw new PathDialException("请选择可用节点。");
        var wire = isGroup || node == "REJECT" ? node :
            AllNodes.FirstOrDefault(item => item.WireName == node)?.WireName ??
            Nodes.FirstOrDefault(item => item.Name == node)?.WireName ?? node;
        if (!routesReady || wire == "REJECT")
        {
            foreach (var route in appRoutes.Values)
            {
                var target = wire == "REJECT" ? "REJECT" : AppTarget(route.App);
                if (route.App.RuleMode)
                    await ApiAsync(HttpMethod.Put, "/proxies/" + route.Bypass,
                        new { name = target == "REJECT" ? "REJECT" : "DIRECT" }, cancellation);
                await ApiAsync(HttpMethod.Put, "/proxies/" + route.Selector, new { name = target }, cancellation);
            }
            routesReady = wire != "REJECT";
        }
        await ApiAsync(HttpMethod.Put, selector, new { name = wire }, cancellation);
        var group = await ApiAsync(HttpMethod.Get, selector, null, cancellation);
        if (group.GetProperty("now").GetString() != wire)
            throw new PathDialException("Mihomo 未确认节点切换。");
        if (resetConnections)
        {
            if (wire == "REJECT") await ApiAsync(HttpMethod.Delete, "/connections", null, cancellation);
            else await ResetGlobalAsync(cancellation);
        }
    }

    public async Task<IReadOnlyList<ActiveConnection>> ConnectionsAsync(CancellationToken cancellation)
    {
        var data = await ApiAsync(HttpMethod.Get, "/connections", null, cancellation);
        if (!data.TryGetProperty("connections", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var apps = appRoutes.Values.ToDictionary(r => r.Selector, r => r.App.Name);
        var names = AllNodes.DistinctBy(n => n.WireName).ToDictionary(n => n.WireName, n => n.Name);
        var result = new List<ActiveConnection>();
        foreach (var entry in list.EnumerateArray())
        {
            if (!entry.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Object) continue;
            string Field(string key) => meta.TryGetProperty(key, out var value) ? value.ToString() : "";
            long Bytes(string key) => entry.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out var amount) ? amount : 0;
            var host = Field("host");
            if (host.Length == 0) host = Field("destinationIP");
            var app = apps.GetValueOrDefault(Field("inboundName"), "共享入口");
            var node = "未知";
            if (entry.TryGetProperty("chains", out var chains) && chains.ValueKind == JsonValueKind.Array)
                foreach (var item in chains.EnumerateArray())
                {
                    var name = item.ToString();
                    if (apps.TryGetValue(name, out var owner)) app = owner;
                    if (name == "DIRECT") node = "直连";
                    if (names.TryGetValue(name, out var display)) node = display;
                }
            result.Add(new(app, host + ":" + Field("destinationPort"), Field("network").ToUpperInvariant(),
                node, Bytes("upload"), Bytes("download")));
        }
        return result;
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
        var query = "?url=" + Uri.EscapeDataString(probeTarget.AbsoluteUri) + "&timeout=3500";
        var path = "/proxies/" + Uri.EscapeDataString(node.WireName) + "/delay";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4.5));
        try
        {
            JsonElement result;
            try { result = await ApiAsync(HttpMethod.Get, path + query, null, timeout.Token, probeClient); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound && node.Provider is not null)
            {
                var provider = Uri.EscapeDataString(node.Provider);
                var name = Uri.EscapeDataString(node.WireName);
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
