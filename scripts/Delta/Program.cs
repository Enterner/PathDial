using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using PathDial.Windows;

if (args.Length < 3) throw new ArgumentException("Expected payload directory, installer and base program(s).");
static Version ReadVersion(string path)
{
    var info = FileVersionInfo.GetVersionInfo(path);
    if (info.ProductName != "PathDial") throw new InvalidDataException("Expected a PathDial program.");
    return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
}

var targetPath = Path.Combine(args[0], "PathDial.exe");
var targetVersion = ReadVersion(targetPath);
var target = File.ReadAllBytes(targetPath);
var prefix = args[1].Replace("-setup.exe", "-from-", StringComparison.Ordinal);
foreach (var source in args.Skip(2))
{
    var version = ReadVersion(source);
    if (version < new Version(0, 1, 4) || version >= targetVersion)
    {
        Console.WriteLine($"Skipping unsupported base {version}: {Path.GetFileName(source)}");
        continue;
    }
    var previous = File.ReadAllBytes(source);
    var hash = Convert.ToHexString(SHA256.HashData(previous));
    using var patch = new MemoryStream();
    using (var zip = new ZipArchive(patch, ZipArchiveMode.Create, true))
    {
        using (var delta = zip.CreateEntry("PathDial.delta").Open()) DeltaBuilder.Create(previous, target, delta);
        zip.CreateEntryFromFile(Path.Combine(args[0], "Documentation.zip"), "Documentation.zip", CompressionLevel.NoCompression);
    }
    if (patch.Length >= new FileInfo(args[1]).Length * 0.85) continue;
    patch.Position = 0;
    using (var zip = new ZipArchive(patch, ZipArchiveMode.Read, true))
    using (var delta = zip.GetEntry("PathDial.delta")!.Open())
    using (var rebuilt = new MemoryStream(target.Length))
    {
        ProgramDelta.Apply(new MemoryStream(previous), delta, rebuilt, default);
        if (!rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length).SequenceEqual(target))
            throw new InvalidDataException("Rebuilt program differs from published program.");
    }
    var path = $"{prefix}{hash[..16]}.pdelta";
    using var output = File.Create(path);
    patch.WriteTo(output);
    Console.WriteLine($"{Path.GetFileName(source)} -> {Path.GetFileName(path)} ({patch.Length:N0} bytes)");
}
