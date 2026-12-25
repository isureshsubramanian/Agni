using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Agni.Runtime;

public static class SameSecret
{
    public static bool Same(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        byte[] firstHash = SHA256.HashData(MemoryMarshal.AsBytes(first.AsSpan()));
        byte[] secondHash = SHA256.HashData(MemoryMarshal.AsBytes(second.AsSpan()));
        return CryptographicOperations.FixedTimeEquals(firstHash, secondHash);
    }
}
