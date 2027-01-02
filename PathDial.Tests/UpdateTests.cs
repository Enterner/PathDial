using System.Text.Json;
using System.Security.Cryptography;
using System.IO.Compression;
using PathDial.Windows;

namespace PathDial.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pathdial-update-").FullName;

    [Fact]
    public void ReleaseFilterSelectsOnlyStableWindowsAssets()
    {
        var hash = new string('a', 64);
        var assets = new[] { "PathDial-0.1.4-win-x64-setup.exe", "update.json",
            "PathDial-0.1.4-win-x64-from-0123456789ABCDEF.pdelta", "PathDial-0.1.4-third-party-sources.zip" }
            .Select((name, id) => new { name, id, size = (id + 1) * 1024L, digest = "sha256:" + hash }).ToArray();
        var data = JsonSerializer.SerializeToElement(new[] {
            new { draft = true, prerelease = false, tag_name = "v0.1.4", assets },
            new { draft = false, prerelease = true, tag_name = "v0.1.4", assets },
            new { draft = false, prerelease = false, tag_name = "v0.1.4", assets }
        });
        var result = Assert.Single(WindowsUpdate.StableWindows(data));
        Assert.Equal(new Version(0, 1, 4), result.Version);
        Assert.Equal(0, result.Installer.Id);
        Assert.Equal(1024L, result.Installer.Size);
        Assert.Equal(1, result.Manifest.Id);
        Assert.Equal(2, Assert.Single(result.Patches).Id);
        Assert.Equal("512 B", WindowsUpdate.FormatSize(512));
        Assert.Equal("1.5 KB", WindowsUpdate.FormatSize(1536));
        Assert.Equal("2.5 MB", WindowsUpdate.FormatSize(2621440));
    }

    [Fact]
    public void DeltaReusesShiftedBlocksAndRejectsCorruptPrograms()
    {
        var previous = new byte[2 * 1024 * 1024];
        new Random(31).NextBytes(previous);
        byte[] target = [..previous.AsSpan(0, 714), 1, 2, 3, ..previous.AsSpan(714)];
        using var delta = new MemoryStream();
        DeltaBuilder.Create(previous, target, delta);
        Assert.True(delta.Length < previous.Length / 4);
        delta.Position = 0;
        using var output = new MemoryStream();
        ProgramDelta.Apply(new MemoryStream(previous), delta, output, default);
        Assert.True(target.AsSpan().SequenceEqual(output.ToArray()));
        delta.Position = 0;
        previous[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => ProgramDelta.Apply(new MemoryStream(previous), delta, Stream.Null, default));
        previous[0] ^= 1;
        delta.GetBuffer()[36] ^= 1;
        delta.Position = 0;
        Assert.Throws<InvalidDataException>(() => ProgramDelta.Apply(new MemoryStream(previous), delta, Stream.Null, default));
    }

    [Fact]
    public void RealDeltaAppliesInPlaceAndCanRollBack()
    {
        var packages = Environment.GetEnvironmentVariable("PATHDIAL_TEST_PACKAGES");
        if (string.IsNullOrEmpty(packages)) return;
        var target = Path.Combine(root, "PathDial.exe");
        using var old = ZipFile.OpenRead(Path.Combine(packages, "v0.1.2", "PathDial-0.1.2-win-x64.zip"));
        old.GetEntry("PathDial.exe")!.ExtractToFile(target);
        old.GetEntry("mihomo.exe")!.ExtractToFile(Path.Combine(root, "mihomo.exe"));
        using var next = ZipFile.OpenRead(Path.Combine(packages, "v0.1.3", "PathDial-0.1.3-win-x64.zip"));
        using var nextProgram = new MemoryStream();
        next.GetEntry("PathDial.exe")!.Open().CopyTo(nextProgram);
        var bytes = nextProgram.ToArray();
        using var patch = new MemoryStream();
        using (var zip = new ZipArchive(patch, ZipArchiveMode.Create, true))
        {
            using (var entry = zip.CreateEntry("PathDial.delta").Open())
                DeltaBuilder.Create(File.ReadAllBytes(target), bytes, entry);
            zip.CreateEntry("Documentation.zip");
        }
        using (var trial = PreparedUpdate.FromDelta(target, patch, new(0, 1, 3), default))
            Assert.Throws<IOException>(() => trial.Apply(_ => throw new IOException("failed launch")));
        Assert.Equal(new Version(0, 1, 2), WindowsUpdate.VersionOf(target));
        patch.Position = 0;
        using var update = PreparedUpdate.FromDelta(target, patch, new(0, 1, 3), default);
        update.Apply(path => Assert.True(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path))));
    }

    [Fact]
    public void SelectsOnlyMatchingDeltaAndFallsBackForChangedKernel()
    {
        var target = Path.Combine(root, "PathDial.exe");
        var kernel = Path.Combine(root, "mihomo.exe");
        File.WriteAllText(target, "previous");
        File.WriteAllText(kernel, "kernel");
        string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        var patch = new WindowsUpdate.Asset($"PathDial-0.1.5-win-x64-from-{Hash(target)[..16]}.pdelta", 3, Hash(target));
        var release = new WindowsUpdate.Release(new(0, 1, 5), new("setup.exe", 1, Hash(target)),
            new("update.json", 2, Hash(target)), [patch]);
        var manifest = new WindowsUpdate.Manifest("0.1.5", new("setup.exe", Hash(target)),
            new() { ["PathDial.exe"] = Hash(target), ["Documentation.zip"] = Hash(target), ["mihomo.exe"] = Hash(kernel) },
            [new(patch.Name, patch.Hash)]);
        using var data = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest));
        var read = WindowsUpdate.ReadManifest(data, release);
        Assert.Equal(patch, WindowsUpdate.SelectPatch(release, read, target));
        File.WriteAllText(kernel, "different");
        Assert.Null(WindowsUpdate.SelectPatch(release, read, target));
    }

    [Fact]
    public async Task DigestChecksWholePackageAndRewinds()
    {
        using var input = new MemoryStream([1, 2, 3]);
        var expected = Convert.ToHexString(SHA256.HashData(input.ToArray()));
        Assert.True(await WindowsUpdate.MatchesAsync(input, expected, default));
        Assert.Equal(0, input.Position);
        input.WriteByte(8);
        Assert.False(await WindowsUpdate.MatchesAsync(input, expected, default));
    }

    [Theory]
    [InlineData("../test.exe")]
    [InlineData("prerequisites/../test")]
    [InlineData("prerequisites/test:ads")]
    [InlineData("prerequisites/..")]
    public void RejectsEscapingEntriesBeforeChangingTarget(string name) => Assert.False(PreparedUpdate.Included(name));

    [Fact]
    public async Task InstallerStagesAndRollsBackWithoutChangingLiveFiles()
    {
        var setup = Environment.GetEnvironmentVariable("PATHDIAL_TEST_SETUP");
        if (string.IsNullOrEmpty(setup)) return;
        var manifest = JsonSerializer.Deserialize<WindowsUpdate.Manifest>(
            File.ReadAllBytes(Environment.GetEnvironmentVariable("PATHDIAL_TEST_MANIFEST")!),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        using var input = File.OpenRead(setup);
        manifest = manifest with { Installer = new("setup.exe", Convert.ToHexString(SHA256.HashData(input))) };
        input.Position = 0;
        var target = Path.Combine(root, "PathDial.exe");
        File.WriteAllText(target, "old");
        File.WriteAllText(Path.Combine(root, "PathDial.install"), "installed");
        using var update = await PreparedUpdate.FromInstallerAsync(target, input, manifest, default);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Throws<IOException>(() => update.Apply(_ => throw new IOException("launch failed")));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.False(File.Exists(Path.Combine(root, "mihomo.exe")));
        input.Position = 0;
        using var retry = await PreparedUpdate.FromInstallerAsync(target, input, manifest, default);
        retry.Apply(path => Assert.Equal(Version.Parse(manifest.Version), WindowsUpdate.VersionOf(path)));
    }

    public void Dispose() => Directory.Delete(root, true);
}
