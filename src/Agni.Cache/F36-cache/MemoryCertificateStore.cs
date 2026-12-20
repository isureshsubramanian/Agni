using System.Collections.Concurrent;

namespace Agni.Cache;

public sealed class MemoryCertificateStore : ICertificateStore
{
    private readonly ConcurrentDictionary<CacheKey, CertificateEntry> entries = new();

    public string? Read(CacheKey key) =>
        entries.TryGetValue(key, out CertificateEntry? entry) ? entry.Read() : null;

    public void Write(CacheKey key, string certificate)
    {
        ArgumentNullException.ThrowIfNull(key);
        entries[key] = CertificateEntry.Create(certificate);
    }
}
