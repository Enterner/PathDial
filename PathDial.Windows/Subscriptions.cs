using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using PathDial.Core;
using YamlDotNet.Serialization;
using static PathDial.Core.Subscription;

namespace PathDial.Windows;

internal sealed record SubscriptionFetch(byte[] Content, SubscriptionUsage? Usage);

internal static class Subscriptions
{
    private const int Limit = 8 * 1024 * 1024;
    internal const string Group = "PathDial 节点";
    internal static readonly HashSet<string> BuiltIns =
        new(["DIRECT", "GLOBAL", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE", Group], StringComparer.Ordinal);

    internal static async Task<byte[]> ReadAsync(Subscription source, int? proxy, CancellationToken cancellation) =>
        (await FetchAsync(source, proxy, cancellation)).Content;

    internal static async Task<SubscriptionFetch> FetchAsync(Subscription source, int? proxy, CancellationToken cancellation)
    {
        try
        {
            if (!source.Remote)
            {
                await using var file = File.OpenRead(source.Value);
                return new(await ReadLimitedAsync(file, cancellation), null);
            }

            if (!TryWebUri(source.Value, out var address))
                throw new PathDialException("请输入有效的 HTTP 或 HTTPS 订阅地址。");
            using var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseProxy = proxy is not null,
                Proxy = proxy is int port ? new LocalProxy(port) : null,
                AutomaticDecompression = DecompressionMethods.All
            };
            using var client = new HttpClient(handler);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("clash.meta/PathDial");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            for (var redirect = 0; redirect < 6; redirect++)
            {
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                    response.Headers.Location is { } location)
                {
                    if (!Uri.TryCreate(address, location, out var next) || !TryWebUri(next.AbsoluteUri, out address))
                        throw new PathDialException("订阅跳转地址无效。");
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new PathDialException($"订阅服务器返回 HTTP {(int)response.StatusCode}。");
                string? userinfo = null;
                if (response.Headers.TryGetValues("Subscription-Userinfo", out var values) ||
                    response.Content.Headers.TryGetValues("Subscription-Userinfo", out values))
                    userinfo = string.Join("; ", values);
                await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
                return new(await ReadLimitedAsync(content, timeout.Token), SubscriptionUsage.Parse(userinfo));
            }
            throw new PathDialException("订阅地址跳转次数过多。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or ArgumentException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            throw new PathDialException("无法读取订阅。请检查文件、地址或网络。");
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream input, CancellationToken cancellation)
    {
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await input.ReadAsync(buffer.AsMemory(), cancellation)) != 0)
        {
            if (output.Length + count > Limit) throw new PathDialException("订阅超过 8 MB。");
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
        }
        if (output.Length == 0) throw new PathDialException("订阅为空。");
        return output.ToArray();
    }

    internal static async Task<(List<Dictionary<object, object>> Proxies, Dictionary<string, object> Providers)>
        ParseAsync(byte[] content, string work, string? localRoot, string adapter, CancellationToken cancellation,
            string namePrefix = "", string filePrefix = "")
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(content).TrimStart('\uFEFF').Trim();
            if (Regex.IsMatch(text, @"^[A-Za-z][\w+.-]*://") ||
                text.Length >= 24 && Regex.IsMatch(text, @"\A[A-Za-z0-9_+/=\s-]+\z"))
            {
                var fileName = filePrefix + "subscription.txt";
                await File.WriteAllTextAsync(Path.Combine(work, fileName), text, cancellation);
                var item = new Dictionary<object, object> { ["type"] = "file", ["path"] = "./" + fileName };
                PinProvider(item, adapter, namePrefix);
                return ([], new() { [filePrefix + "subscription"] = item });
            }

            var document = new DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization()
                .Build().Deserialize<Dictionary<object, object>>(text);
            if (document is null) throw new PathDialException("订阅没有可用节点。");
            var proxies = new List<Dictionary<object, object>>();
            var names = new HashSet<string>(BuiltIns, StringComparer.Ordinal);
            if (document.TryGetValue("proxies", out var rawProxies))
            {
                if (rawProxies is not List<object> list) throw new PathDialException("订阅里的 proxies 格式无效。");
                foreach (var raw in list)
                {
                    if (raw is not Dictionary<object, object> proxy ||
                        !proxy.TryGetValue("name", out var id) || id is not string name ||
                        string.IsNullOrWhiteSpace(name) || !names.Add(name))
                        throw new PathDialException("订阅含有空白、重复或保留节点名称。");
                    if (namePrefix.Length > 0) proxy["name"] = namePrefix + name;
                    if (adapter.Length > 0) { proxy["interface-name"] = adapter; proxy["mptcp"] = false; }
                    proxies.Add(proxy);
                }
            }

            var providers = new Dictionary<string, object>();
            if (document.TryGetValue("proxy-providers", out var rawProviders))
            {
                if (rawProviders is not Dictionary<object, object> groups)
                    throw new PathDialException("订阅里的 proxy-providers 格式无效。");
                foreach (var (key, raw) in groups)
                {
                    if (key is not string name || raw is not Dictionary<object, object> item)
                        throw new PathDialException("代理集合定义无效。");
                    var path = $"{filePrefix}provider-{providers.Count}.yaml";
                    var provider = new Dictionary<object, object>();
                    switch (item.GetValueOrDefault("type"))
                    {
                        case "http" when item.GetValueOrDefault("url") is string url && TryWebUri(url, out _):
                            provider["type"] = "http";
                            provider["url"] = url;
                            provider["path"] = "./" + path;
                            provider["proxy"] = "DIRECT";
                            provider["interval"] = 3600;
                            if (item.GetValueOrDefault("header") is Dictionary<object, object> headers)
                                provider["header"] = headers;
                            break;
                        case "file" when localRoot is not null && item.GetValueOrDefault("path") is string local:
                            var resolved = Path.GetFullPath(local, localRoot);
                            var relative = Path.GetRelativePath(localRoot, resolved);
                            if (Path.IsPathRooted(relative) || relative == ".." ||
                                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                                IsReparsePoint(localRoot, relative))
                                throw new PathDialException("本地代理集合须位于订阅目录中，且路径不能经过链接。");
                            var bytes = await ReadAsync(new(resolved, false), null, cancellation);
                            await File.WriteAllBytesAsync(Path.Combine(work, path), bytes, cancellation);
                            provider["type"] = "file";
                            provider["path"] = "./" + path;
                            break;
                        case "inline" when item.GetValueOrDefault("payload") is List<object> payload:
                            provider["type"] = "inline";
                            provider["payload"] = payload;
                            break;
                        default:
                            throw new PathDialException("代理集合格式无效，或远程订阅引用了本地文件。");
                    }
                    foreach (var property in new[] { "filter", "exclude-filter", "exclude-type", "override" })
                        if (item.TryGetValue(property, out var value)) provider[property] = value;
                    PinProvider(provider, adapter, namePrefix);
                    providers.Add(filePrefix + name, provider);
                }
            }

            if (proxies.Count == 0 && providers.Count == 0) throw new PathDialException("订阅没有可用节点。");
            return (proxies, providers);
        }
        catch (Exception error) when (error is YamlDotNet.Core.YamlException or ArgumentException or IOException)
        {
            throw new PathDialException("无法解析 Clash YAML、节点列表或 Base64 订阅。");
        }
    }

    private static bool IsReparsePoint(string directory, string relative)
    {
        foreach (var child in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            directory = Path.Combine(directory, child);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private static void PinProvider(Dictionary<object, object> provider, string adapter, string namePrefix)
    {
        if (adapter.Length == 0 && namePrefix.Length == 0) return;
        var overrides = provider.GetValueOrDefault("override") as Dictionary<object, object> ?? new();
        overrides.Remove("override-expr");
        if (adapter.Length > 0)
        {
            overrides["interface-name"] = adapter;
            overrides["mptcp"] = false;
        }
        if (namePrefix.Length > 0)
        {
            var existing = overrides.GetValueOrDefault("additional-prefix") as string ?? "";
            overrides["additional-prefix"] = namePrefix + existing;
        }
        provider["override"] = overrides;
    }

    private sealed class LocalProxy(int port) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => new($"http://127.0.0.1:{port}");
        public bool IsBypassed(Uri host) => false;
    }
}
