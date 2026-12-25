using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Agni.Web.Access;

internal static class PhoneCodes
{
    internal const int SecretSize = 20;
    private const int ClockToleranceSteps = 20;

    internal static long? Match(SecretStorage secrets, AccessAccount account, string? code, DateTimeOffset now)
    {
        if (code?.Length != 6 || !code.AsSpan().ContainsOnlyDigits())
            return null;

        Span<byte> secret = stackalloc byte[SecretSize];
        try
        {
            if (!secrets.TryDecrypt(account.SealedPhone, secret, Purpose(account.Id)))
                return null;

            long current = now.ToUnixTimeSeconds() / 30;
            long? match = null;
            for (long step = current - 1; step <= current + 1; step++)
            {
                if (step >= 0 && CryptographicOperations.FixedTimeEquals(
                    MemoryMarshal.AsBytes(code.AsSpan()), MemoryMarshal.AsBytes(Generate(secret, step).AsSpan())))
                    match = step;
            }

            bool clockMovedBack = account.LastPhoneStep > current + ClockToleranceSteps;
            return clockMovedBack || match > account.LastPhoneStep ? match : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    internal static string Purpose(Guid accountId) => "phone:" + accountId.ToString("N");

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350", Justification = "RFC 6238 HMAC-SHA1 interoperability with authenticator apps.")]
    internal static string Generate(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secret, counter, hash);
        int offset = hash[^1] & 15;
        int digits = (BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & int.MaxValue) % 1_000_000;
        return digits.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static bool ContainsOnlyDigits(this ReadOnlySpan<char> code) =>
        !code.ContainsAnyExceptInRange('0', '9');
}
