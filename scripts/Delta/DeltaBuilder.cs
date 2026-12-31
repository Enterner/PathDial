using System.Security.Cryptography;
using PathDial.Windows;

internal static class DeltaBuilder
{
    // Content-defined boundaries let matching resume after an insertion shifts the rest of the bundle.
    private static readonly ulong[] Gear = Enumerable.Range(0, 256)
        .Select(i => BitConverter.ToUInt64(SHA256.HashData([(byte)i]))).ToArray();

    private static IEnumerable<(int Offset, int Length, string Hash)> Blocks(byte[] data)
    {
        int start = 0;
        ulong gear = 0;
        for (int i = 0; i < data.Length; i++)
        {
            gear = unchecked((gear << 1) + Gear[data[i]]);
            var length = i + 1 - start;
            if (i + 1 < data.Length && length < ProgramDelta.MaxBlock &&
                (length < 4096 || (gear & 0x3fff) != 0)) continue;
            yield return (start, length, Convert.ToHexString(SHA256.HashData(data.AsSpan(start, length))));
            start = i + 1;
            gear = 0;
        }
    }

    internal static void Create(byte[] previous, byte[] target, Stream patch)
    {
        var index = new Dictionary<string, int>();
        foreach (var block in Blocks(previous)) index.TryAdd(block.Hash, block.Offset);
        using var writer = new BinaryWriter(patch, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(ProgramDelta.Magic);
        writer.Write(SHA256.HashData(previous));
        writer.Write(SHA256.HashData(target));
        writer.Write(target.Length);
        foreach (var block in Blocks(target))
        {
            var offset = index.GetValueOrDefault(block.Hash, -1);
            writer.Write(offset);
            writer.Write(block.Length);
            if (offset < 0) writer.Write(target, block.Offset, block.Length);
        }
    }
}
