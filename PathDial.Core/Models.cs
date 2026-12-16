using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace PathDial.Core;

public sealed record Subscription(string Value, bool Remote)
{
    public static bool TryWebUri(string source, out Uri address)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0)
        {
            address = uri;
            return true;
        }
        address = null!;
        return false;
    }
}
public sealed record SubscriptionProfile(Subscription Source, string Name = "", string Node = "");
public sealed record AppProfile(string Name, string Path, string Directory = "", string Arguments = "",
    string Method = "auto", bool Selected = true, bool MatchFolder = false, bool Chromium = false);
public sealed record SubnetRule(string Id, string Name, string Subnet, string Interface,
    string Mode = SubnetRule.Pin, bool Enabled = true)
{
    public const string Restrict = "nic_only_subnet";
    public const string Pin = "subnet_only_nic";

    public static string Normalize(string input)
    {
        var parts = input.Trim().Split('/');
        if (!IPAddress.TryParse(parts[0], out var address) || parts.Length > 2 || parts[0].Contains('%') ||
            address.AddressFamily == AddressFamily.InterNetwork && !ValidIpv4(parts[0]))
            throw new PathDialException("请输入有效的 IPv4 或 IPv6 网段。");
        var bytes = address.GetAddressBytes();
        var bits = bytes.Length * 8;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out bits) || bits < 1 || bits > bytes.Length * 8))
            throw new PathDialException("网段前缀长度无效。请指定比默认路由更具体的网段。");
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] &= (byte)(255 << (8 - Math.Clamp(bits - 8 * i, 0, 8)));
        return $"{new IPAddress(bytes)}/{bits}";
    }

    private static bool ValidIpv4(string address)
    {
        var octets = address.Split('.');
        return octets.Length == 4 && octets.All(octet => octet.Length is >= 1 and <= 3 &&
            (octet.Length == 1 || octet[0] != '0') && octet.All(char.IsAsciiDigit));
    }
}

public sealed record Settings
{
    public static IReadOnlyList<string> ProbeUrls { get; } =
    [
        "https://cp.cloudflare.com/generate_204",
        "https://www.gstatic.com/generate_204",
        "https://www.google.com/generate_204"
    ];
    public string ProbeUrl { get; init; } = ProbeUrls[0];
    public string Mihomo { get; init; } = "";
    public string Proxifyre { get; init; } = "";
    public Subscription? Subscription { get; init; }
    public string SubscriptionName { get; init; } = "";
    [JsonIgnore]
    public IReadOnlyList<SubscriptionProfile> OtherSubscriptions { get; init; } = [];
    [JsonIgnore]
    public IEnumerable<SubscriptionProfile> Profiles => Subscription is null ? OtherSubscriptions :
        OtherSubscriptions.Prepend(new(Subscription, SubscriptionName, Node));

    public Settings WithProfiles(IEnumerable<SubscriptionProfile> profiles)
    {
        var ordered = profiles.DistinctBy(profile => profile.Source).ToArray();
        var current = ordered.FirstOrDefault();
        return this with
        {
            Subscription = current?.Source, SubscriptionName = current?.Name ?? "",
            Node = current?.Node ?? "", OtherSubscriptions = ordered.Skip(1).ToArray()
        };
    }

    public string Node { get; init; } = "";
    public string Egress { get; init; } = "";
    public string Mode { get; init; } = EngineMode.ProxiFyre;
    public bool AutoRecoverEgress { get; init; }
    public bool NotifyEgressDrop { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;
    public IReadOnlyList<AppProfile> Apps { get; init; } = [];
    public IReadOnlyList<SubnetRule> SubnetRules { get; init; } = [];
}

public static class EngineMode
{
    public const string ProxiFyre = "proxifyre";
    public const string Launch = "launch";
    public static bool Known(string mode) => mode is ProxiFyre or Launch;
}

public sealed class PathDialException(string message) : Exception(message);
public sealed record Node(string Name, string Protocol, string? Provider = null);
public sealed record Traffic(int Count = 0, long Upload = 0, long Download = 0);
public sealed record EngineStatus(IReadOnlyDictionary<string, int> Counts, string Message = "");
public enum SessionState { Disconnected, Connected, Blocked, Faulted }

public interface IKernel : IAsyncDisposable
{
    IReadOnlyList<Node> Nodes { get; }
    bool Alive { get; }
    Task SelectAsync(string node, bool resetConnections, CancellationToken cancellation);
    Task<Traffic> TrafficAsync(CancellationToken cancellation);
    Task<int?> ProbeAsync(Node node, CancellationToken cancellation);
}

public interface ITakeover : IAsyncDisposable
{
    Task<EngineStatus> UpdateAsync(IReadOnlyList<AppProfile> apps, CancellationToken cancellation);
}

public interface ISessionPlatform
{
    bool IsOnline(string adapter);
    ValueTask<IAsyncDisposable> AcquireAsync(string mode, CancellationToken cancellation);
    Task<IKernel> LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false);
    Task<ITakeover> StartAsync(Settings settings, IKernel kernel, CancellationToken cancellation);
}
