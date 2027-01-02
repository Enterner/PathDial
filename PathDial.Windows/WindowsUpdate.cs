using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using PathDial.Core;

namespace PathDial.Windows;

public static class WindowsUpdate
{
    private const string Repository = "https://api.github.com/repos/Enterner/PathDial";
    private const string Packages = Repository + "/contents/packages";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
    static WindowsUpdate() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("PathDial-Windows/1.0");

    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "PathDial.install"));

    public static bool IsPublished => !File.Exists(Path.Combine(AppContext.BaseDirectory, "PathDial.dll")) &&
        VersionOf(Environment.ProcessPath) != null;

    public static Version? VersionOf(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !Path.GetFileName(path).Equals("PathDial.exe", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.ProductName == "PathDial" && info.OriginalFilename == "PathDial.dll"
                ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    public readonly record struct UpdateProgress(string Status, double? Fraction = null);

    internal sealed record Asset(string Name, long Id, string Hash, long Size = 0);
    internal sealed record Release(Version Version, Asset Installer, Asset Manifest, Asset[] Patches);
    internal sealed record Download(string Name, string Sha256);
    internal sealed record Manifest(string Version, Download Installer, Dictionary<string, string> Files, Download[] Patches);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static IEnumerable<Release> StableWindows(JsonElement releases)
    {
        foreach (var item in releases.EnumerateArray())
        {
            if (item.GetProperty("draft").GetBoolean() || item.GetProperty("prerelease").GetBoolean()) continue;
            if (!Version.TryParse(item.GetProperty("tag_name").GetString()?.TrimStart('v'), out var v) ||
                v.Build < 0 || v.Revision >= 0) continue;
            var assets = new List<Asset>();
            foreach (var entry in item.GetProperty("assets").EnumerateArray())
            {
                if (!entry.TryGetProperty("digest", out var field) || field.GetString() is not { Length: 71 } hash ||
                    !hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) continue;
                var size = entry.TryGetProperty("size", out var sizeField) && sizeField.TryGetInt64(out var bytes) && bytes > 0 ? bytes : 0L;
                assets.Add(new(entry.GetProperty("name").GetString()!, entry.GetProperty("id").GetInt64(), hash[7..], size));
            }
            var setup = assets.Find(a => a.Name == $"PathDial-{v}-win-x64-setup.exe");
            var manifest = assets.Find(a => a.Name == "update.json");
            if (setup != null && manifest != null)
                yield return new(v, setup, manifest, assets.Where(a => a.Name.EndsWith(".pdelta", StringComparison.Ordinal)).ToArray());
        }
    }

    private static HttpClient? CreateProxyClient(string? proxyUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl) || !Uri.TryCreate(proxyUrl, UriKind.Absolute, out var uri)) return null;
        var baseUri = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;
        var proxy = new WebProxy(baseUri);
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var sep = uri.UserInfo.IndexOf(':');
            proxy.Credentials = sep >= 0
                ? new NetworkCredential(Uri.UnescapeDataString(uri.UserInfo[..sep]), Uri.UnescapeDataString(uri.UserInfo[(sep + 1)..]))
                : new NetworkCredential(Uri.UnescapeDataString(uri.UserInfo), "");
        }
        var client = new HttpClient(new SocketsHttpHandler { Proxy = proxy, UseProxy = true }) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PathDial-Windows/1.0");
        return client;
    }

    private static async Task<Release?> LatestReleaseAsync(CancellationToken token, string? proxyUrl = null)
    {
        using var proxied = CreateProxyClient(proxyUrl);
        if (proxied is not null)
        {
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(token);
                t.CancelAfter(TimeSpan.FromSeconds(25));
                var r = await proxied.GetFromJsonAsync<JsonElement>($"{Repository}/releases", t.Token);
                return StableWindows(r).MaxBy(item => item.Version);
            }
            catch (Exception e) when (Retryable(e, token)) { }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var response = await Client.GetFromJsonAsync<JsonElement>($"{Repository}/releases", timeout.Token);
        return StableWindows(response).MaxBy(r => r.Version);
    }

    public static async Task<Version?> LatestAsync(CancellationToken token, string? proxyUrl = null) =>
        (await LatestReleaseAsync(token, proxyUrl))?.Version;

    internal static Manifest ReadManifest(Stream input, Release release)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(input, Json);
        if (manifest?.Version != release.Version.ToString() || manifest.Installer?.Name != release.Installer.Name ||
            !string.Equals(manifest.Installer.Sha256, release.Installer.Hash, StringComparison.OrdinalIgnoreCase) ||
            manifest.Files == null || manifest.Patches == null ||
            !manifest.Files.ContainsKey("PathDial.exe") || !manifest.Files.ContainsKey("mihomo.exe") ||
            !manifest.Files.ContainsKey("Documentation.zip") ||
            manifest.Files.Any(f => !PreparedUpdate.Included(f.Key) || f.Value is not { Length: 64 }))
            throw new InvalidDataException("更新清单与正式发布包不匹配。");
        return manifest;
    }

    internal static bool FileMatches(string path, string hash)
    {
        if (!File.Exists(path)) return false;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    internal static Asset? SelectPatch(Release release, Manifest manifest, string current)
    {
        if (release.Patches.Length == 0) return null;
        var root = Path.GetDirectoryName(current)!;
        foreach (var (name, hash) in manifest.Files)
            if (name is not ("PathDial.exe" or "Documentation.zip") && !FileMatches(Path.Combine(root, name), hash))
                return null;
        using var input = File.OpenRead(current);
        var id = Convert.ToHexString(SHA256.HashData(input))[..16];
        var file = $"PathDial-{release.Version}-win-x64-from-{id}.pdelta";
        return release.Patches.FirstOrDefault(a => a.Name == file && manifest.Patches.Any(p =>
            p.Name == file && string.Equals(p.Sha256, a.Hash, StringComparison.OrdinalIgnoreCase)));
    }

    public static Task<PreparedUpdate?> PrepareAsync(string current, IProgress<string> status, CancellationToken token, string? proxyUrl = null) =>
        PrepareAsync(current, new Progress<UpdateProgress>(p => status.Report(p.Status)), token, proxyUrl);

    public static async Task<PreparedUpdate?> PrepareAsync(string current, IProgress<UpdateProgress> status, CancellationToken token, string? proxyUrl = null)
    {
        var version = VersionOf(current) ?? throw new PathDialException("请从 Windows 安装版使用更新功能。");
        status.Report(new("正在检查 GitHub 上的 Windows 版本…"));
        var release = await LatestReleaseAsync(token, proxyUrl);
        if (release == null || release.Version <= version) return null;
        status.Report(new("正在获取更新清单…"));
        using var json = TemporaryFile();
        await DownloadVerifiedAsync(release.Manifest, release.Version, json, status, token, trackProgress: false, proxyUrl);
        var manifest = ReadManifest(json, release);
        try
        {
            if (SelectPatch(release, manifest, current) is { } asset)
            {
                status.Report(new($"正在下载 Windows {release.Version} 增量更新…", asset.Size > 0 ? 0.0 : null));
                using var data = TemporaryFile();
                await DownloadVerifiedAsync(asset, release.Version, data, status, token, trackProgress: true, proxyUrl);
                status.Report(new("正在复用本地数据块并校验新版程序…"));
                return PreparedUpdate.FromDelta(current, data, release.Version, token, manifest);
            }
        }
        catch (Exception error) when (Retryable(error, token))
        {
            status.Report(new("增量更新不可用，正在获取完整安装程序…"));
        }

        status.Report(new($"正在下载 Windows {release.Version} 安装程序，下载期间代理保持运行…", release.Installer.Size > 0 ? 0.0 : null));
        using var setup = TemporaryFile();
        await DownloadVerifiedAsync(release.Installer, release.Version, setup, status, token, trackProgress: true, proxyUrl);
        status.Report(new("正在从安装程序提取并校验文件…"));
        return await PreparedUpdate.FromInstallerAsync(current, setup, manifest, token);
    }

    private static bool Retryable(Exception error, CancellationToken token) => !token.IsCancellationRequested &&
        error is IOException or InvalidDataException or HttpRequestException or OperationCanceledException or PathDialException;

    private static FileStream TemporaryFile() => new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);

    private static async Task DownloadVerifiedAsync(Asset asset, Version version, FileStream temp,
        IProgress<UpdateProgress> status, CancellationToken token, bool trackProgress, string? proxyUrl = null)
    {
        using var proxied = CreateProxyClient(proxyUrl);
        if (proxied is not null)
        {
            try
            {
                await DownloadAsync(proxied, asset, version, temp, status, false, token, trackProgress);
                if (await MatchesAsync(temp, asset.Hash, token)) return;
            }
            catch (Exception e) when (Retryable(e, token)) { }
            temp.SetLength(0);
        }
        try
        {
            await DownloadAsync(Client, asset, version, temp, status, false, token, trackProgress);
            if (!await MatchesAsync(temp, asset.Hash, token)) throw new InvalidDataException();
            return;
        }
        catch (Exception e) when (Retryable(e, token))
        {
            status.Report(new("下载中断，正在尝试同版本仓库镜像…"));
            temp.SetLength(0);
            await DownloadAsync(proxied ?? Client, asset, version, temp, status, true, token, trackProgress);
        }
        if (!await MatchesAsync(temp, asset.Hash, token)) throw new PathDialException("更新文件校验失败，已取消更新。");
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1048576) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / 1048576.0:0.0} MB";
    }

    private static async Task DownloadAsync(HttpClient http, Asset asset, Version v, FileStream temp, IProgress<UpdateProgress> status,
        bool mirror, CancellationToken token, bool trackProgress)
    {
        var url = mirror ? $"{Packages}/v{v}/{asset.Name}?ref=main"
            : $"{Repository}/releases/assets/{asset.Id}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(mirror ? "application/vnd.github.raw+json" : "application/octet-stream");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stall = TimeSpan.FromSeconds(25);
        timeout.CancelAfter(stall);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (asset.Name != "update.json" && response.Content.Headers.ContentType?.MediaType == "application/json")
            throw new HttpRequestException("GitHub 未返回更新文件。");
        var total = response.Content.Headers.ContentLength is > 0 and var contentLength ? contentLength : asset.Size;
        if (trackProgress && total > 0)
            status.Report(new($"正在下载 Windows {v} · 0.0 MB / {FormatSize(total)} (0%)", 0.0));
        using var download = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[81920];
        long reported = 0;
        var lastReportAt = Environment.TickCount64;
        double speedBps = 0;
        while (true)
        {
            timeout.CancelAfter(stall);
            var read = await download.ReadAsync(buffer, timeout.Token);
            if (read == 0) break;
            await temp.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
            if (!trackProgress) continue;
            var now = Environment.TickCount64;
            var elapsedMs = now - lastReportAt;
            var done = total > 0 && temp.Length >= total;
            if (!done && (temp.Length - reported < 131072 || elapsedMs < 150) && elapsedMs < 400) continue;
            if (elapsedMs > 0)
            {
                var instant = (temp.Length - reported) * 1000.0 / elapsedMs;
                speedBps = speedBps <= 0 ? instant : (speedBps * 2.0 + instant) / 3.0;
            }
            reported = temp.Length;
            lastReportAt = now;
            var speedText = speedBps > 0 ? $" · {FormatSize((long)speedBps)}/s" : "";
            if (total > 0)
            {
                var fraction = Math.Clamp((double)reported / total, 0.0, 1.0);
                status.Report(new($"正在下载 Windows {v} · {FormatSize(reported)} / {FormatSize(total)}{speedText}", fraction));
            }
            else
            {
                status.Report(new($"正在下载 Windows {v} · 已下载 {FormatSize(reported)}{speedText}"));
            }
        }
        if (trackProgress && total > 0 && reported < temp.Length)
            status.Report(new($"正在下载 Windows {v} · {FormatSize(temp.Length)} / {FormatSize(total)} (100%)", 1.0));
    }

    internal static async Task<bool> MatchesAsync(Stream input, string digest, CancellationToken token)
    {
        input.Position = 0;
        var hash = await SHA256.HashDataAsync(input, token);
        input.Position = 0;
        return Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class PreparedUpdate : IDisposable
{
    private readonly string root;
    private readonly string stage;
    private readonly string backup;
    private readonly List<string> files = [];
    public string Target => Path.Combine(root, "PathDial.exe");

    private PreparedUpdate(string target)
    {
        root = Path.GetDirectoryName(target)!;
        var id = Guid.NewGuid().ToString("N");
        stage = Path.Combine(root, ".pathdial-stage-" + id);
        backup = Path.Combine(root, File.Exists(Path.Combine(root, "PathDial.install"))
            ? ".pathdial-previous" : ".pathdial-backup-" + id);
        Directory.CreateDirectory(stage);
    }

    internal static bool Included(string name) =>
        name is "PathDial.exe" or "mihomo.exe" or "Documentation.zip" ||
        (name.StartsWith("prerequisites/", StringComparison.Ordinal) &&
         name.Split('/') is [_, var file] && file.Length > 0 &&
         file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !file.EndsWith(' ') && !file.EndsWith('.'));

    private void Add(string name, Stream source)
    {
        if (name.Split('/').Any(s => s is "" or "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            s.EndsWith(' ') || s.EndsWith('.'))) throw new InvalidDataException("更新包路径无效。");
        var path = Path.Combine(stage, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(output);
        files.Add(name);
    }

    internal static PreparedUpdate FromDelta(string target, Stream input, Version version, CancellationToken token, WindowsUpdate.Manifest? manifest = null)
    {
        var update = new PreparedUpdate(target);
        try
        {
            using var archive = new ZipArchive(input, ZipArchiveMode.Read, true);
            var delta = archive.GetEntry("PathDial.delta") ?? throw new InvalidDataException();
            var docs = archive.GetEntry("Documentation.zip") ?? throw new InvalidDataException();
            using (var previous = File.OpenRead(target))
            using (var patch = delta.Open())
            using (var output = File.Create(Path.Combine(update.stage, "PathDial.exe")))
                ProgramDelta.Apply(previous, patch, output, token);
            update.files.Add("PathDial.exe");
            using (var stream = docs.Open()) update.Add("Documentation.zip", stream);
            update.Validate(version, delta: true);
            if (manifest != null) update.CheckFiles(manifest);
            return update;
        }
        catch { update.Dispose(); throw; }
    }

    private void CheckFiles(WindowsUpdate.Manifest manifest)
    {
        foreach (var (name, hash) in manifest.Files)
            if (!WindowsUpdate.FileMatches(Path.Combine(files.Contains(name) ? stage : root, name), hash))
                throw new InvalidDataException($"更新文件校验失败：{name}");
    }

    internal static async Task<PreparedUpdate> FromInstallerAsync(string target, Stream input,
        WindowsUpdate.Manifest manifest, CancellationToken token)
    {
        var update = new PreparedUpdate(target);
        try
        {
            var exe = Path.Combine(update.stage, "setup.exe");
            using (var output = File.Open(exe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output, token);
            using var locked = File.OpenRead(exe);
            if (!await WindowsUpdate.MatchesAsync(locked, manifest.Installer.Sha256, token))
                throw new InvalidDataException("安装程序校验失败。");
            using var process = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false, WorkingDirectory = update.stage, CreateNoWindow = true,
                ArgumentList = { "/PathDialStage=1", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }
            }) ?? throw new IOException("无法提取安装文件。");
            // Inno Setup stops in InitializeSetup after extraction, without modifying the live installation.
            await process.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
            foreach (var name in manifest.Files.Keys)
            {
                if (!Included(name)) throw new InvalidDataException("安装文件路径无效。");
                var dest = Path.Combine(update.stage, name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(Path.Combine(update.stage, "payload", name), dest);
                update.files.Add(name);
            }
            update.Validate(Version.Parse(manifest.Version), delta: false);
            update.CheckFiles(manifest);
            return update;
        }
        catch { update.Dispose(); throw; }
    }

    private void Validate(Version version, bool delta)
    {
        var kernel = Path.Combine(delta ? root : stage, "mihomo.exe");
        if (WindowsUpdate.VersionOf(Path.Combine(stage, "PathDial.exe")) != version ||
            !File.Exists(kernel) || new FileInfo(kernel).Length == 0)
            throw new PathDialException("更新程序版本或内核文件无效。");
    }

    // Keep the original paths for shortcuts and scheduled tasks. Never replace the user's directory.
    internal void Apply(Action<string> launch)
    {
        var changed = new Stack<(string Target, string? Original)>();
        try
        {
            foreach (var file in files.OrderBy(f => f == "PathDial.exe"))
            {
                var dest = Path.Combine(root, file);
                for (var dir = Path.GetDirectoryName(dest); dir != root && dir != null; dir = Path.GetDirectoryName(dir))
                    if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("更新目标包含目录链接。");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? original = null;
                if (File.Exists(dest))
                {
                    original = Path.Combine(backup, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Move(dest, original, overwrite: true);
                }
                changed.Push((dest, original));
                File.Move(Path.Combine(stage, file), dest);
            }
            launch(Target);
        }
        catch
        {
            foreach (var (dest, original) in changed)
            {
                if (original != null) File.Move(original, dest, true);
                else File.Delete(dest);
            }
            throw;
        }
    }

    public bool InstallAndLaunch(Action? beforeLaunch = null)
    {
        var ready = false;
        Apply(path =>
        {
            var id = Guid.NewGuid().ToString("N");
            using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\PathDial.Ready." + id);
            beforeLaunch?.Invoke();
            using var child = Process.Start(new ProcessStartInfo(path) {
                UseShellExecute = false, WorkingDirectory = root, ArgumentList = { "--updated", id }
            }) ?? throw new IOException("无法启动新版。");
            for (var i = 0; i < 150; i++)
            {
                if (signal.WaitOne(100)) { ready = true; return; }
                if (child.HasExited) throw new IOException("新版在启动时退出。");
            }
            // A slow but live child may already own the proxy. Never launch a second copy.
        });
        return ready;
    }

    public void Dispose()
    {
        try { Directory.Delete(stage, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
