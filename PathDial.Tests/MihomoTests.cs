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
                Assert.Equal("Cached", Assert.Single(warm.Nodes).Name);
            Assert.Equal(count, Volatile.Read(ref requests));
            config = "proxies: []"u8.ToArray();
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
