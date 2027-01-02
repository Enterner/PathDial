using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PathDial.Core;

namespace PathDial.Windows;

internal sealed class ProxiFyreEngine : ITakeover
{
    private static readonly Regex Package = new(
        @"^([a-z]:\\Program Files\\WindowsApps\\)([^\\]+?)_\d+(?:\.\d+){1,3}_[^\\]+\\.+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SharedFolders = new(
        ["desktop", "downloads", "documents", "system32", "syswow64", "windows", "temp", "tmp"], ProcessCatalog.Paths);
    private static readonly HashSet<string> GenericHelpers = new(
        ("cmd powershell pwsh conhost wt windowsterminal openconsole bash sh wsl git ssh scp python pythonw py " +
         "conda mamba pip pip3 node npm npx bun deno uv svchost rundll32 reg sc netsh taskkill tasklist netstat " +
         "ping curl where findstr tar robocopy xcopy explorer msiexec werfault").Split(' ').Select(name => name + ".exe"),
        ProcessCatalog.Paths);

    private readonly string executable;
    private readonly Mihomo core;
    private readonly HashSet<string> forbidden;
    private readonly ProxiFyreConfig config;
    private readonly AppTrees trees = new();
    private readonly Dictionary<string, string> helpers = new(ProcessCatalog.Paths);
    private AppProfile[] previous = [];
    internal sealed record Rule(string Path, int Port);
    private Rule[] entries = [];
    private Process? child;
    private WindowsJob? job;

    internal ProxiFyreEngine(string executable, string kernelPath, Mihomo core)
    {
        if (!File.Exists(executable))
            throw new PathDialException("请在网络与设置中指定 ProxiFyre.exe。");
        WindowsPlatform.VerifyProxiFyreOwnership();
        this.executable = Path.GetFullPath(executable);
        this.core = core;
        forbidden = new([Environment.ProcessPath!, Path.GetFullPath(kernelPath), this.executable], ProcessCatalog.Paths);
        config = new(Path.GetDirectoryName(this.executable)!);
    }

    internal static string? PackagePrefix(string path)
    {
        var match = Package.Match(path);
        return match.Success ? match.Groups[1].Value + match.Groups[2].Value + "_" : null;
    }

    public Task<EngineStatus> UpdateAsync(IReadOnlyList<AppProfile> apps, CancellationToken cancellation) =>
        UpdateProfilesAsync(apps, cancellation);

    public async Task<EngineStatus> UpdateProfilesAsync(IReadOnlyList<AppProfile> profiles, CancellationToken cancellation)
    {
        var apps = profiles.Where(app => app.Selected).ToArray();
        var current = ProcessCatalog.Validate(apps, forbidden, packages: true);
        var changed = !previous.SequenceEqual(current);
        if (changed) { helpers.Clear(); trees.Reset(); }
        var visible = current.Length == 0 ? [] : trees.Scan(current, PackagePrefix,
            process => process.Id == Environment.ProcessId || process.Id == core.Pid || forbidden.Contains(process.Path));
        foreach (var (process, root) in visible)
        {
            var directory = Path.GetDirectoryName(root)!;
            if (directory.Length > 3 && !SharedFolders.Contains(Path.GetFileName(directory)) &&
                !ProcessCatalog.IsSystem(process.Path) && !GenericHelpers.Contains(Path.GetFileName(process.Path)) &&
                process.Path.StartsWith(directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) &&
                !forbidden.Contains(process.Path))
                helpers[process.Path] = root;
        }
        var ports = current.ToDictionary(a => a.Path, core.PortFor, ProcessCatalog.Paths);
        var next = current.Select(a => new Rule(EntryFor(a), ports[a.Path]))
            .Concat(current.SelectMany(a => a.ExtraPaths.Select(p => new Rule(p, ports[a.Path]))))
            .Concat(helpers.OrderBy(h => h.Key, ProcessCatalog.Paths).Select(h => new Rule(h.Key, ports[h.Value])))
            .DistinctBy(r => r.Path, ProcessCatalog.Paths).ToArray();
        foreach (var app in current)
            if (next.Any(r => r.Port != ports[app.Path] && app.Path.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase)))
                throw new PathDialException($"「{app.Name}」与其他应用的目录或包规则重叠，请取消按文件夹匹配。");
        if (next.Length > 0)
        {
            // An explicit off switch takes precedence over directory and helper matches.
            var excluded = profiles.Where(app => !app.Selected && Path.IsPathFullyQualified(app.Path))
                .Where(app => next.Any(rule => app.Path.StartsWith(rule.Path, StringComparison.OrdinalIgnoreCase)))
                .Select(app => new Rule(app.Path, 0)).ToArray();
            next = [.. next, .. excluded];
        }
        if (!entries.SequenceEqual(next) || next.Length > 0 && child?.HasExited != false)
        {
            if (next.Length == 0)
            {
                await StopChildAsync();
                config.Restore();
            }
            else
            {
                config.Verify();
                var external = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
                try
                {
                    if (external.Any(process => process.Id != child?.Id) || WindowsPlatform.ServiceRunning("ProxiFyreService"))
                        throw new PathDialException("另一会话已占用 ProxiFyre。");
                }
                finally { foreach (var process in external) process.Dispose(); }
                try { await RestartAsync(next, cancellation); }
                catch
                {
                    if (entries.Length > 0 && !entries.SequenceEqual(next))
                    {
                        try { await RestartAsync(entries, CancellationToken.None); }
                        catch { config.Restore(); }
                    }
                    else config.Restore();
                    throw;
                }
            }
            entries = next;
        }
        previous = current;
        var counts = visible.GroupBy(item => item.Root, ProcessCatalog.Paths)
            .ToDictionary(group => group.Key, group => group.Count(), ProcessCatalog.Paths);
        return new(counts, next.Length == 0 ? "待命 · 打开应用开关即可接管" : "ProxiFyre 接管中 · TCP / UDP");
    }

    private string EntryFor(AppProfile app)
    {
        var package = PackagePrefix(app.Path);
        if (package is not null && !forbidden.Any(item => item.StartsWith(package, StringComparison.OrdinalIgnoreCase)))
            return package;
        var folder = Path.GetDirectoryName(app.Path)!.TrimEnd('\\') + "\\";
        return app.MatchFolder && folder.Length > 3 && !ProcessCatalog.IsSystem(folder) &&
            !SharedFolders.Contains(Path.GetFileName(folder.TrimEnd('\\'))) &&
            !forbidden.Any(item => item.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) ? folder : app.Path;
    }

    internal static byte[] SerializeRules(Rule[] rules, string username, string password) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            logLevel = "Error",
            excludes = rules.Where(rule => rule.Port == 0).Select(rule => rule.Path).ToArray(),
            proxies = rules.Where(rule => rule.Port != 0).GroupBy(rule => rule.Port).Select(group => new
            {
                appNames = group.Select(rule => rule.Path).ToArray(), socks5ProxyEndpoint = $"127.0.0.1:{group.Key}",
                supportedProtocols = new[] { "TCP", "UDP" }, username, password
            }).ToArray()
        });

    private async Task RestartAsync(Rule[] rules, CancellationToken cancellation)
    {
        await StopChildAsync();
        config.Apply(SerializeRules(rules, core.User, core.Password));
        try
        {
            job = new();
            child = job.Start(executable, $"\"{executable}\"", Path.GetDirectoryName(executable)!, null, 0x08000000);
            await Task.Delay(350, cancellation);
            if (child.HasExited) throw new PathDialException($"ProxiFyre 启动后退出（{child.ExitCode}）。请检查驱动和引擎配置。");
        }
        catch (Win32Exception)
        {
            await StopChildAsync();
            throw new PathDialException("Windows 无法启动 ProxiFyre。");
        }
        catch { await StopChildAsync(); throw; }
    }

    private async Task StopChildAsync()
    {
        var previousJob = job;
        var previousChild = child;
        job = null;
        child = null;
        try
        {
            if (previousJob is not null) await previousJob.StopAsync();
            if (previousChild is not null) await previousChild.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally { previousChild?.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopChildAsync(); }
        finally { config.Restore(); }
    }
}

internal sealed class ProxiFyreConfig
{
    private readonly string path;
    private readonly string journal;
    private Journal? owner;

    internal ProxiFyreConfig(string directory)
    {
        path = Path.Combine(directory, "app-config.json");
        journal = Path.Combine(directory, "pathdial-config-recovery.json");
        if (File.Exists(journal))
        {
            owner = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(journal)) ??
                throw new PathDialException("ProxiFyre 配置恢复记录损坏。");
            Restore();
        }
    }

    private static string? Hash(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
    private byte[]? Read() => File.Exists(path) ? File.ReadAllBytes(path) : null;

    internal void Verify()
    {
        if (owner is not null && Hash(Read()) != owner.Written)
            throw new PathDialException("ProxiFyre 配置已由外部修改。");
    }

    internal void Apply(byte[] bytes)
    {
        Verify();
        var original = owner is null ? Read() : owner.Original;
        var previous = owner;
        var next = new Journal(original, Hash(bytes)!, previous?.Written);
        AtomicFile.Write(journal, JsonSerializer.SerializeToUtf8Bytes(next));
        try
        {
            AtomicFile.Write(path, bytes);
            owner = next;
        }
        catch
        {
            if (previous is null) File.Delete(journal);
            else AtomicFile.Write(journal, JsonSerializer.SerializeToUtf8Bytes(previous));
            throw;
        }
    }

    internal void Restore()
    {
        if (owner is null) return;
        var hash = Hash(Read());
        if (hash == owner.Written || owner.Prior is not null && hash == owner.Prior)
        {
            if (owner.Original is null) File.Delete(path);
            else AtomicFile.Write(path, owner.Original);
        }
        File.Delete(journal);
        owner = null;
    }

    private sealed record Journal(byte[]? Original, string Written, string? Prior);
}
