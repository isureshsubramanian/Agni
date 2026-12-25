using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Agni.Web.Access;

internal static class AccessPasswords
{
    internal const int Rounds = 220_000;
    private static readonly PasswordHasher<object> s_hasher = new(
        Options.Create(new PasswordHasherOptions { IterationCount = Rounds }));
    private static readonly object s_user = new();
    private static readonly byte[] s_dummySalt = RandomNumberGenerator.GetBytes(16);
    private static readonly byte[] s_dummyHash = RandomNumberGenerator.GetBytes(32);

    internal static bool Fits(string? password, int minimum)
    {
        if (password is null || password.Length > 256)
            return false;

        ReadOnlySpan<char> remaining = password.AsSpan();
        int count = 0;
        while (!remaining.IsEmpty)
        {
            if (++count > 128 || Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done)
                return false;

            remaining = remaining[consumed..];
        }

        return count >= minimum;
    }

    internal static string Hash(string password) => s_hasher.HashPassword(s_user, password);

    internal static bool Verify(string? stored, string password, out bool upgrade)
    {
        Span<byte> formatted = stackalloc byte[61];
        bool recognized = stored?.Length == 84 &&
            Convert.TryFromBase64String(stored, formatted, out int written) && written == formatted.Length &&
            formatted[0] == 1 && BinaryPrimitives.ReadUInt32BigEndian(formatted[1..]) == 2 &&
            BinaryPrimitives.ReadUInt32BigEndian(formatted[9..]) == 16;
        int rounds = recognized ? BinaryPrimitives.ReadInt32BigEndian(formatted[5..]) : Rounds;
        recognized &= rounds is > 0 and <= Rounds;
        rounds = recognized ? rounds : Rounds;
        ReadOnlySpan<byte> salt = recognized ? formatted.Slice(13, 16) : s_dummySalt;
        ReadOnlySpan<byte> expected = recognized ? formatted[29..] : s_dummyHash;
        Span<byte> derived = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password, salt, derived, rounds, HashAlgorithmName.SHA512);
        bool equal = CryptographicOperations.FixedTimeEquals(derived, expected);
        if (rounds < Rounds)
            Rfc2898DeriveBytes.Pbkdf2(password, s_dummySalt, derived, Rounds - rounds, HashAlgorithmName.SHA512);

        CryptographicOperations.ZeroMemory(derived);
        upgrade = recognized && equal && rounds < Rounds;
        return recognized && equal;
    }
}
