using System.Security.Cryptography;

namespace Agni.Web.Access;

internal sealed class CookieProtection(SecretStorage secrets)
{
    private const string Current = "current";
    private const int KeyIdSize = 16;
    private const int TokenEnd = KeyIdSize + AccessTokens.Size;
    private const int SignatureSize = 32;
    private const int WireSize = TokenEnd + SignatureSize;
    internal const byte Session = 1;
    internal const byte Challenge = 2;

    internal string? Create(IAccessTransaction transaction, DateTimeOffset now, byte purpose, out string digest)
    {
        digest = "";
        string? id = transaction.Read<CurrentCookieKey>(Current)?.Id;
        CookieSigningKey? stored = id is null ? null : transaction.Read<CookieSigningKey>(id);
        Span<byte> key = stackalloc byte[SignatureSize];
        try
        {
            if (stored is not null && !secrets.TryDecrypt(stored.SealedKey, key, "cookie:" + id))
                return null;

            if (stored is null || now - stored.Created >= TimeSpan.FromDays(90))
            {
                id = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyIdSize));
                RandomNumberGenerator.Fill(key);
                transaction.Write(id, new CookieSigningKey(now, secrets.Encrypt(key, "cookie:" + id)), now.AddDays(92));
                transaction.Write(Current, new CurrentCookieKey(id));
            }

            Span<byte> payload = stackalloc byte[WireSize];
            if (!AccessTokens.Decode(id, payload[..KeyIdSize]))
                return null;

            Span<byte> number = payload[KeyIdSize..TokenEnd];
            RandomNumberGenerator.Fill(number);
            Sign(key, purpose, payload[..TokenEnd], payload[TokenEnd..]);
            digest = AccessTokens.Digest(number);
            return Convert.ToHexString(payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal string? Open(IAccessTransaction transaction, string? value, byte purpose)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        if (!AccessTokens.Decode(value, payload) || !payload[TokenEnd..].ContainsAnyExcept((byte)0))
            return null;

        string id = Convert.ToHexString(payload[..KeyIdSize]);
        if (transaction.Read<CookieSigningKey>(id) is not { } stored)
            return null;

        Span<byte> key = stackalloc byte[SignatureSize];
        try
        {
            if (!secrets.TryDecrypt(stored.SealedKey, key, "cookie:" + id))
                return null;

            Span<byte> expected = stackalloc byte[SignatureSize];
            Sign(key, purpose, payload[..TokenEnd], expected);
            return CryptographicOperations.FixedTimeEquals(payload[TokenEnd..], expected)
                ? AccessTokens.Digest(payload[KeyIdSize..TokenEnd])
                : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void Sign(ReadOnlySpan<byte> key, byte purpose, ReadOnlySpan<byte> payload, Span<byte> output)
    {
        Span<byte> message = stackalloc byte[1 + TokenEnd];
        message[0] = purpose;
        payload.CopyTo(message[1..]);
        HMACSHA256.HashData(key, message, output);
    }
}
