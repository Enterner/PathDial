using System.Security.Cryptography;

namespace PathDial.Windows;

// PDD1: magic, base and target SHA-256, target size, then (source offset, length).
// Offset -1 is followed by literal bytes. No filenames or executable instructions.
internal static class ProgramDelta
{
    internal const int Magic = 0x31444450;
    internal const int MaxBlock = 65536;
    internal const int MaxProgram = 512 * 1024 * 1024;

    internal static void Apply(Stream previous, Stream patch, Stream output, CancellationToken token)
    {
        using var reader = new BinaryReader(patch, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != Magic || !reader.ReadBytes(32).AsSpan().SequenceEqual(SHA256.HashData(previous)))
            throw new InvalidDataException("增量包与当前程序不匹配。");
        var expected = reader.ReadBytes(32);
        var remaining = reader.ReadInt32();
        if (remaining is <= 0 or > MaxProgram) throw new InvalidDataException("增量包大小无效。");
        var buffer = new byte[MaxBlock];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int offset = reader.ReadInt32(), length = reader.ReadInt32();
            if (length is <= 0 or > MaxBlock || length > remaining || offset < -1 ||
                (offset >= 0 && offset > previous.Length - length))
                throw new InvalidDataException("增量包数据块无效。");
            var source = offset < 0 ? patch : previous;
            if (offset >= 0) previous.Position = offset;
            source.ReadExactly(buffer, 0, length);
            output.Write(buffer, 0, length);
            hash.AppendData(buffer, 0, length);
            remaining -= length;
        }
        if (patch.ReadByte() != -1 || !expected.AsSpan().SequenceEqual(hash.GetHashAndReset()))
            throw new InvalidDataException("合成后的程序校验失败。");
    }
}
