using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PathDial.Core;

namespace PathDial.Windows;

internal sealed record SubscriptionSnapshot(byte[] Content, Dictionary<string, byte[]> Providers, SubscriptionUsage? Usage = null);

internal sealed class SubscriptionCache(string directory)
{
    private static byte[] Key(Subscription source) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(source.Value));

    private string FileName(Subscription source) =>
        Path.Combine(directory, "subscriptions", Convert.ToHexString(Key(source)) + ".bin");

    internal DateTime? Updated(Subscription source)
    {
        var file = FileName(source);
        return File.Exists(file) ? File.GetLastWriteTime(file) : null;
    }

    internal SubscriptionUsage? Usage(Subscription source) => Read(source)?.Usage;

    internal SubscriptionSnapshot? Read(Subscription source)
    {
        var file = FileName(source);
        if (!File.Exists(file)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Key(source), DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<SubscriptionSnapshot>(bytes);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(Subscription source, SubscriptionSnapshot snapshot)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        AtomicFile.Write(FileName(source), ProtectedData.Protect(bytes, Key(source), DataProtectionScope.CurrentUser));
    }

    internal void Remove(Subscription source)
    {
        if (source.Remote) File.Delete(FileName(source));
    }
}
