using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace AgniWatch;

[DebuggerDisplay(Secret.Removed)]
internal sealed class SecretEntry
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly SecretValue current;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly byte[] currentHash;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly byte[] oldHash;

    private readonly DateTimeOffset? until;
    private readonly TimeProvider clock;
    private int expired;

    public SecretEntry(SecretValue current, SecretValue? old, DateTimeOffset? until, TimeProvider clock)
    {
        this.current = current;
        this.until = until;
        this.clock = clock;
        currentHash = new byte[SHA256.HashSizeInBytes];
        Hash(current.Reveal(), currentHash);
        oldHash = new byte[SHA256.HashSizeInBytes];
        if (old is not null && !Expired())
        {
            Hash(old.Reveal(), oldHash);
        }
    }

    [JsonIgnore]
    public SecretValue Current => current;

    public bool Matches(string candidate)
    {
        if (!SecretSource.IsValue(candidate))
        {
            return false;
        }

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        Hash(candidate, hash);
        bool matchesCurrent = CryptographicOperations.FixedTimeEquals(hash, currentHash);
        bool matchesOld = CryptographicOperations.FixedTimeEquals(hash, oldHash);
        CryptographicOperations.ZeroMemory(hash);
        return matchesCurrent | (matchesOld & (until.HasValue && !Expired()));
    }

    internal bool Expired()
    {
        if (until is { } cutoff && clock.GetUtcNow() >= cutoff)
        {
            Interlocked.Exchange(ref expired, 1);
        }

        return Volatile.Read(ref expired) != 0;
    }

    private static void Hash(string value, Span<byte> hash)
    {
        Span<byte> bytes = stackalloc byte[SecretSource.MostValueBytes];
        int count = Utf8.GetBytes(value, bytes);
        try
        {
            SHA256.HashData(bytes[..count], hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes[..count]);
        }
    }

    public override string ToString() => Secret.Removed;
}
