using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PathDial.Core;

namespace PathDial.Windows;

public sealed record SettingsResult(Settings Settings, bool Imported, bool SubscriptionNeedsEntry);

public sealed class SettingsStore(string? localAppData = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };
    private readonly string data = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public string CurrentFile => Path.Combine(data, "PathDial", "app-settings.json");
    public string? LegacyFile
    {
        get
        {
            var directory = Path.Combine(data, "VPNPlusPlus");
            return new[] { "app-settings.json", "settings.json" }
                .Select(name => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        }
    }

    public SettingsResult Load(bool import)
    {
        var currentExists = File.Exists(CurrentFile);
        var path = currentExists ? CurrentFile : import ? LegacyFile : null;
        if (path is null)
        {
            var defaults = new Settings();
            Save(defaults);
            return new(defaults, false, false);
        }
        JsonObject document;
        try
        {
            document = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ??
                throw new JsonException();
        }
        catch (JsonException) { throw new PathDialException("配置文件格式无效。"); }

        var needsEntry = false;
        var source = document["subscription"] as JsonObject;
        if (Bool(source, "remote"))
        {
            try
            {
                var raw = Convert.FromBase64String(String(document, "subscription_dpapi"));
                var value = ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
                source!["value"] = new UTF8Encoding(false, true).GetString(value);
            }
            catch (Exception error) when (error is CryptographicException or ArgumentException or FormatException)
            {
                document.Remove("subscription");
                source = null;
                needsEntry = true;
            }
        }

        var mode = String(document, "mode");
        var settings = new Settings
        {
            Mihomo = String(document, "mihomo"),
            Proxifyre = String(document, "proxifyre"),
            Node = String(document, "node"),
            Egress = String(document, "egress"),
            Mode = EngineMode.Known(mode) ? mode : EngineMode.ProxiFyre,
            AutoRecoverEgress = Bool(document, "auto_recover_egress"),
            NotifyEgressDrop = Bool(document, "notify_egress_drop", true),
            MinimizeToTray = Bool(document, "minimize_to_tray", true),
            Subscription = source is not null && String(source, "value") is { Length: > 0 } valueText
                ? new(valueText, Bool(source, "remote")) : null,
            Apps = Entries(document, "apps").Select(app => new AppProfile(String(app, "name"), String(app, "path"),
                String(app, "directory"), String(app, "arguments"), String(app, "method") is "env" or "chromium" ?
                String(app, "method") : "auto", Bool(app, "selected", true),
                Bool(app, "match_folder"), Bool(app, "chromium")))
                .Where(app => app.Path.Length > 0).DistinctBy(app => app.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            SubnetRules = Entries(document, "subnet_rules").Select(ReadRule).OfType<SubnetRule>().ToArray()
        };
        if (!currentExists) Save(settings);
        return new(settings, !currentExists, needsEntry);
    }

    public void Save(Settings settings)
    {
        var document = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
        if (settings.Subscription is { Remote: true } source)
        {
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(source.Value), null,
                DataProtectionScope.CurrentUser);
            document["subscription"] = new JsonObject { ["remote"] = true };
            document["subscription_dpapi"] = Convert.ToBase64String(encrypted);
        }
        AtomicFile.Write(CurrentFile, Encoding.UTF8.GetBytes(document.ToJsonString(Json)));
    }

    private static IEnumerable<JsonObject> Entries(JsonObject document, string key) =>
        document[key] is JsonArray list ? list.OfType<JsonObject>() : [];

    private static string String(JsonObject? document, string key) =>
        document?[key] is JsonValue value && value.TryGetValue<string>(out var result) ? result : "";

    private static bool Bool(JsonObject? objectNode, string key, bool fallback = false) =>
        objectNode?[key] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : fallback;

    private static SubnetRule? ReadRule(JsonObject rule)
    {
        var id = String(rule, "id");
        var adapter = String(rule, "interface");
        var mode = String(rule, "mode");
        if (adapter.Length == 0 || mode is not ("" or SubnetRule.Pin or SubnetRule.Restrict)) return null;
        try
        {
            return new(id.Length == 0 ? Guid.NewGuid().ToString("N") : id, String(rule, "name"),
                SubnetRule.Normalize(String(rule, "subnet")), adapter,
                mode == SubnetRule.Restrict ? mode : SubnetRule.Pin, Bool(rule, "enabled", true));
        }
        catch (PathDialException) { return null; }
    }
}

internal static class AtomicFile
{
    public static void Write(string destination, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
