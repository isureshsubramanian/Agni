using System.Security.Cryptography;
using System.Text;

namespace Agni.Web.Access;

internal static class AccessTokens
{
    internal const int Size = 32;

    internal static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(Size));

    internal static string Digest(ReadOnlySpan<byte> number) => Convert.ToHexString(SHA256.HashData(number));

    internal static string DigestText(string text) => Digest(Encoding.UTF8.GetBytes(text).AsSpan());

    internal static string? Digest(string? number)
    {
        Span<byte> bytes = stackalloc byte[Size];
        return Decode(number, bytes) ? Digest(bytes) : null;
    }

    internal static bool Decode(string? value, Span<byte> bytes) =>
        value?.Length == bytes.Length * 2 &&
        Convert.FromHexString(value, bytes, out _, out _) == System.Buffers.OperationStatus.Done;
}
