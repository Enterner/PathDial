using System.Net;
using System.Net.Sockets;
using System.Text;
using PathDial.Core;
using PathDial.Windows;

namespace PathDial.Tests;

public sealed class MihomoTests
{
    [Fact]
    public async Task LoopbackMihomoLoadsProvidersAndSwitchesNodes()
    {
        var executable = Environment.GetEnvironmentVariable("PATHDIAL_TEST_MIHOMO");
        if (string.IsNullOrWhiteSpace(executable)) return;
        Assert.True(File.Exists(executable), "PATHDIAL_TEST_MIHOMO must point to an existing executable.");
        var root = Directory.CreateTempSubdirectory("pathdial-mihomo-test-").FullName;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var fixture = RespondAsync(listener, cancellation.Token);
        try
        {
            var subscription = Path.Combine(root, "subscription.yaml");
            await File.WriteAllTextAsync(subscription, $"""
                proxies:
                  - name: 节点 A
                    type: http
                    server: 127.0.0.1
                    port: {port}
                proxy-providers:
                  fixture:
                    type: inline
                    payload:
                      - name: 节点 B
                        type: http
                        server: 127.0.0.1
                        port: {port}
                """, cancellation.Token);

            var source = new Settings { Mihomo = executable, Subscription = new(subscription, false), Mode = EngineMode.Launch };
            var check = new Uri($"http://127.0.0.1:{port}/generate_204");
            await using var kernel = await Mihomo.LoadAsync(source, null, cancellation.Token, check);
            Assert.Equal(new[] { "节点 A", "节点 B" }, kernel.Nodes.Select(node => node.Name));
            await kernel.SelectAsync("节点 A", false, cancellation.Token);
            using var existing = new TcpClient();
            await existing.ConnectAsync(IPAddress.Loopback, ((Mihomo)kernel).Port, cancellation.Token);
            var connection = existing.GetStream();
            var request = $"CONNECT 127.0.0.1:{port} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n";
            await connection.WriteAsync(Encoding.ASCII.GetBytes(request), cancellation.Token);
            using var reader = new StreamReader(connection, Encoding.ASCII, leaveOpen: true);
            var handshake = await reader.ReadLineAsync(cancellation.Token);
            Assert.Contains("200", handshake ?? "");
            string? line;
            do { line = await reader.ReadLineAsync(cancellation.Token); } while (!string.IsNullOrEmpty(line));
            for (var retry = 0; retry < 20 && (await kernel.TrafficAsync(cancellation.Token)).Count == 0; retry++)
                await Task.Delay(50, cancellation.Token);
            Assert.True((await kernel.TrafficAsync(cancellation.Token)).Count > 0);
            await kernel.SelectAsync("节点 B", true, cancellation.Token);
            Assert.Null(await reader.ReadLineAsync(cancellation.Token));
            await kernel.SelectAsync("REJECT", true, cancellation.Token);
            Assert.Equal(0, (await kernel.TrafficAsync(cancellation.Token)).Count);
            foreach (var node in kernel.Nodes)
                Assert.NotNull(await kernel.ProbeAsync(node, cancellation.Token));
        }
        finally
        {
            await cancellation.CancelAsync();
            await fixture;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoopbackMihomoLoadsRemoteSubscriptionThroughFixedOutlet()
    {
        var executable = Environment.GetEnvironmentVariable("PATHDIAL_TEST_MIHOMO");
        if (string.IsNullOrWhiteSpace(executable)) return;
        Assert.True(File.Exists(executable), "PATHDIAL_TEST_MIHOMO must point to an existing executable.");
        var loopback = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .First(adapter => adapter.GetIPProperties().UnicastAddresses
                .Any(address => address.Address.Equals(IPAddress.Loopback)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var body = Encoding.UTF8.GetBytes("""
            proxies:
              - {name: Remote node, type: http, server: 127.0.0.1, port: 8080}
            """);
        var fixture = RespondAsync(listener, cancellation.Token, _ => body);
        try
        {
            var source = new Settings
            {
                Mihomo = executable,
                Subscription = new($"http://127.0.0.1:{port}/subscription", true),
                Mode = EngineMode.Launch
            };
            await using var kernel = await Mihomo.LoadAsync(source, new(loopback.Name, ["udp://1.1.1.1:53"]), cancellation.Token);
            Assert.Equal("Remote node", Assert.Single(kernel.Nodes).Name);
        }
        finally
        {
            await cancellation.CancelAsync();
            await fixture;
        }
    }

    [Fact]
    public async Task CachedSubscriptionAndProviderSurviveFailedRefreshAndOfflineRestart()
    {
        var executable = Environment.GetEnvironmentVariable("PATHDIAL_TEST_MIHOMO");
        if (string.IsNullOrWhiteSpace(executable)) return;
        var root = Directory.CreateTempSubdirectory("pathdial-cache-test-").FullName;
        var cache = new SubscriptionCache(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var source = new Subscription($"http://127.0.0.1:{port}/subscription", true);
        var settings = new Settings { Mihomo = executable, Subscription = source, Mode = EngineMode.Launch };
        var config = Encoding.UTF8.GetBytes($"""
            proxy-providers:
              test:
                type: http
                url: http://127.0.0.1:{port}/provider
            """);
        var provider = "proxies: [{name: Cached, type: http, server: 127.0.0.1, port: 8080}]"u8.ToArray();
        var requests = 0;
        using var server = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        var fixture = RespondAsync(listener, server.Token, request =>
        {
            Interlocked.Increment(ref requests);
            return request!.Contains("/provider") ? provider : config;
        });
        try
        {
            await using (var initial = await Mihomo.LoadAsync(settings, null, cancellation.Token, cache: cache))
                Assert.Equal("Cached", Assert.Single(initial.Nodes).Name);
            var count = Volatile.Read(ref requests);
            Assert.True(count >= 2);
            await using (var warm = await Mihomo.LoadAsync(settings, null, cancellation.Token, cache: cache))
            {
                Assert.Equal("Cached", Assert.Single(warm.Nodes).Name);
                Assert.Equal(count, Volatile.Read(ref requests));
                config = "proxies: []"u8.ToArray();
                await Assert.ThrowsAsync<PathDialException>(() => warm.ReloadAsync(settings, cancellation.Token, refresh: true));
                Assert.Equal("Cached", Assert.Single(warm.Nodes).Name);
                await warm.SelectAsync("Cached", false, cancellation.Token);
                Assert.True(warm.Alive);
            }
            count++;
            Assert.Equal(count, Volatile.Read(ref requests));
            await Assert.ThrowsAsync<PathDialException>(() =>
                Mihomo.LoadAsync(settings, null, cancellation.Token, cache: cache, refresh: true));
            Assert.Equal(count + 1, Volatile.Read(ref requests));
            await server.CancelAsync();
            await fixture;
            listener.Stop();
            await using var offline = await Mihomo.LoadAsync(settings, null, cancellation.Token, cache: cache);
            Assert.Equal("Cached", Assert.Single(offline.Nodes).Name);
        }
        finally
        {
            await server.CancelAsync();
            await fixture;
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(EngineMode.ProxiFyre)]
    [InlineData(EngineMode.Launch)]
    public async Task IndependentAppRoutesSurviveGlobalSwitchAndReload(string mode)
    {
        var exe = Environment.GetEnvironmentVariable("PATHDIAL_TEST_MIHOMO");
        if (string.IsNullOrWhiteSpace(exe)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        using var a = new TcpListener(IPAddress.Loopback, 0);
        using var b = new TcpListener(IPAddress.Loopback, 0);
        a.Start();
        b.Start();
        var file = Path.GetTempFileName();
        var peers = new List<TcpClient>();
        try
        {
            await File.WriteAllTextAsync(file, $"""
                proxies:
                  - name: Alpha
                    type: http
                    server: 127.0.0.1
                    port: {((IPEndPoint)a.LocalEndpoint).Port}
                  - name: Beta
                    type: http
                    server: 127.0.0.1
                    port: {((IPEndPoint)b.LocalEndpoint).Port}
                """, token);
            var settings = new Settings { Mihomo = exe, Subscription = new(file, false), Mode = mode };
            var sub = settings.Profiles.First().EffectiveId;
            var group = new StrategyGroup("test", "Test", Members: [new(sub, "Alpha")]);
            var pinned = new AppProfile("fixed", @"C:\fixed.exe", RouteNode: new(sub, "Beta"));
            var grouped = new AppProfile("group", @"C:\group.exe", RouteGroupId: group.Id);
            settings = settings.WithActivePreset(p => p with { Groups = [group], Apps = [pinned, grouped] });
            await using var kernel = (Mihomo)await Mihomo.LoadAsync(settings, null, token);
            await kernel.SelectAsync("Alpha", false, token);
            var validation = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "-t", "-d", Path.GetDirectoryName(kernel.ConfigPath)!, "-f", kernel.ConfigPath }
            };
            using var validator = System.Diagnostics.Process.Start(validation)!;
            var report = await validator.StandardOutput.ReadToEndAsync(token);
            await validator.WaitForExitAsync(token);
            Assert.True(validator.ExitCode == 0, report);
            var port = kernel.PortFor(pinned);
            async Task<TcpClient> Connect(int inbound, TcpListener expected)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, inbound, token);
                if (mode == EngineMode.ProxiFyre)
                {
                    var tunnel = client.GetStream();
                    await tunnel.WriteAsync(new byte[] { 5, 1, 2 }, token);
                    var status = new byte[2];
                    await tunnel.ReadExactlyAsync(status, token);
                    Assert.Equal(new byte[] { 5, 2 }, status);
                    var user = Encoding.ASCII.GetBytes(kernel.User);
                    var pass = Encoding.ASCII.GetBytes(kernel.Password);
                    byte[] auth = [1, (byte)user.Length, .. user, (byte)pass.Length, .. pass];
                    await tunnel.WriteAsync(auth, token);
                    await tunnel.ReadExactlyAsync(status, token);
                    Assert.Equal(new byte[] { 1, 0 }, status);
                    await tunnel.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, 48, 57 }, token);
                    var reply = new byte[10];
                    await tunnel.ReadExactlyAsync(reply, token);
                    Assert.Equal(0, reply[1]);
                }
                else await client.GetStream().WriteAsync("CONNECT 127.0.0.1:12345 HTTP/1.1\r\nHost: 127.0.0.1:12345\r\n\r\n"u8.ToArray(), token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(4000);
                while (true)
                {
                    var server = await expected.AcceptTcpClientAsync(limit.Token);
                    var stream = server.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var header = await reader.ReadLineAsync(token);
                    if (header?.StartsWith("CONNECT cp.cloudflare.com") == true) { server.Dispose(); continue; }
                    Assert.StartsWith("CONNECT 127.0.0.1:12345", header);
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), token);
                    peers.Add(server);
                    if (mode == EngineMode.ProxiFyre) return client;
                    using var handshake = new StreamReader(client.GetStream(), leaveOpen: true);
                    Assert.Contains("200", await handshake.ReadLineAsync(token) ?? "");
                    while (!string.IsNullOrEmpty(await handshake.ReadLineAsync(token))) { }
                    return client;
                }
            }
            using var fixedConnection = await Connect(port, b);
            await kernel.SelectAsync("Beta", true, token);
            using var policyConnection = await Connect(kernel.PortFor(grouped), a);
            var snapshot = await kernel.ConnectionsAsync(token);
            for (var i = 0; i < 20 && !snapshot.Any(c => c.Application == "group" && c.Node == "Alpha"); i++)
            {
                await Task.Delay(50, token);
                snapshot = await kernel.ConnectionsAsync(token);
            }
            Assert.Contains(snapshot, c => c.Application == "fixed" && c.Node == "Beta" && c.Destination.EndsWith(":12345", StringComparison.Ordinal));
            Assert.Contains(snapshot, c => c.Application == "group" && c.Node == "Alpha");
            await peers[0].GetStream().WriteAsync("alive"u8.ToArray(), token);
            var check = new byte[5];
            await fixedConnection.GetStream().ReadExactlyAsync(check, token);
            Assert.Equal("alive", Encoding.ASCII.GetString(check));
            await kernel.SelectAsync(group.WireName, true, token);
            await kernel.ReloadAsync(settings, token);
            await kernel.SelectAsync("Alpha", true, token);
            Assert.Equal(port, kernel.PortFor(pinned));
            using var after = await Connect(port, b);
            var browser = pinned with { RuleMode = true, RouteNode = null };
            await kernel.ReloadAsync(settings.WithActivePreset(p => p with { Apps = [browser] }), token);
            await kernel.SelectAsync("Alpha", true, token);
            using var ruleValidator = System.Diagnostics.Process.Start(validation)!;
            var ruleReport = await ruleValidator.StandardOutput.ReadToEndAsync(token);
            await ruleValidator.WaitForExitAsync(token);
            Assert.True(ruleValidator.ExitCode == 0, ruleReport);
            if (mode == EngineMode.Launch)
            {
                using var local = new TcpListener(IPAddress.Loopback, 0);
                local.Start();
                async Task Request(string destination, TcpListener expected)
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, kernel.PortFor(browser), token);
                    var request = $"CONNECT {destination} HTTP/1.1\r\nHost: {destination}\r\n\r\n";
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request), token);
                    while (true)
                    {
                        using var peer = await expected.AcceptTcpClientAsync(token);
                        if (expected == local) return;
                        using var proxy = new StreamReader(peer.GetStream());
                        var header = await proxy.ReadLineAsync(token);
                        if (header?.StartsWith("CONNECT cp.cloudflare.com") == true) continue;
                        Assert.StartsWith($"CONNECT {destination}", header);
                        return;
                    }
                }
                await Request(local.LocalEndpoint.ToString()!, local);
                await Request("8.8.8.8:12345", a);
                await kernel.SelectAsync("Beta", true, token);
                await Request("8.8.8.8:12345", b);
                var missing = browser with { RouteNode = new(sub, "removed") };
                await kernel.ReloadAsync(settings.WithActivePreset(p => p with { Apps = [missing] }), token);
                await kernel.SelectAsync("Beta", true, token);
                using var denied = new TcpClient();
                await denied.ConnectAsync(IPAddress.Loopback, kernel.PortFor(missing), token);
                var req = $"CONNECT {local.LocalEndpoint} HTTP/1.1\r\nHost: {local.LocalEndpoint}\r\n\r\n";
                await denied.GetStream().WriteAsync(Encoding.ASCII.GetBytes(req), token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(2500);
                try
                {
                    while (await denied.GetStream().ReadAsync(new byte[128], deadline.Token) > 0) { }
                }
                catch (IOException) { /* Mihomo may reset rejected tunnels. */ }
                Assert.False(local.Pending());
            }
            var changed = pinned with { RouteNode = new(sub, "Alpha") };
            await kernel.ReloadAsync(settings.WithActivePreset(p => p with { Apps = [changed] }), token);
            await kernel.SelectAsync("Beta", true, token);
            using var switched = await Connect(port, a);
            await kernel.SelectAsync("REJECT", true, token);
        }
        finally { foreach (var peer in peers) peer.Dispose(); File.Delete(file); }
    }

    private static async Task RespondAsync(TcpListener server, CancellationToken cancellation, Func<string?, byte[]>? response = null)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(cancellation);
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var request = await reader.ReadLineAsync(cancellation);
                string? line;
                do { line = await reader.ReadLineAsync(cancellation); } while (!string.IsNullOrEmpty(line));
                if (response is not null)
                {
                    var subscription = response(request);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {subscription.Length}\r\nConnection: close\r\n\r\n"), cancellation);
                    await stream.WriteAsync(subscription, cancellation);
                    continue;
                }
                if (request?.StartsWith("CONNECT ", StringComparison.Ordinal) == true)
                {
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), cancellation);
                    do { line = await reader.ReadLineAsync(cancellation); } while (!string.IsNullOrEmpty(line));
                }
                await Task.Delay(25, cancellation);
                await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }
}
