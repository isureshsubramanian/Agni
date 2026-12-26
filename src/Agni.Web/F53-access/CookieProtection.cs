using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Agni.Web.Access;

internal sealed class CookieProtection(SecretStorage secrets)
{
    private const int KeyIdSize = 16;
    private const int TokenEnd = KeyIdSize + AccessTokens.Size;
    private const int SignatureSize = 32;
    private const int WireSize = TokenEnd + SignatureSize;
    internal const byte Session = 1;
    internal const byte Challenge = 2;

    private ImmutableDictionary<string, CookieSigningKey> _keys = ImmutableDictionary<string, CookieSigningKey>.Empty;

    internal void Learn(IEnumerable<CookieSigningKey> keys) =>
        Volatile.Write(ref _keys, keys.ToImmutableDictionary(static key => key.Id, StringComparer.Ordinal));

    internal bool? IsSigned(string? value, byte purpose)
    {
        byte[] payload = new byte[WireSize];
        if (!AccessTokens.Decode(value, payload))
            return false;

        return Volatile.Read(ref _keys).TryGetValue(Convert.ToHexString(payload.AsSpan(0, KeyIdSize)), out CookieSigningKey? key)
            ? Verify(key, payload, purpose) is not null
            : null;
    }

    internal async ValueTask<IssuedCookie?> CreateAsync(IAccessTransaction transaction, DateTimeOffset now, byte purpose,
        CancellationToken cancellationToken)
    {
        CookieSigningKey? stored = await transaction.FindNewestCookieKeyAsync(cancellationToken).ConfigureAwait(false);
        byte[] key = new byte[SignatureSize];
        try
        {
            if (stored is not null && !secrets.TryDecrypt(stored.SealedKey, key, "cookie:" + stored.Id))
                return null;

            string id;
            if (stored is null || now - stored.Created >= TimeSpan.FromDays(90))
            {
                id = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyIdSize));
                RandomNumberGenerator.Fill(key);
                await transaction.AddCookieKeyAsync(new CookieSigningKey(id, now, secrets.Encrypt(key, "cookie:" + id)),
                    now.AddDays(92), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                id = stored.Id;
            }

            return Issue(key, id, purpose);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal async ValueTask<bool> FitsAsync(IAccessTransaction transaction, CancellationToken cancellationToken)
    {
        byte[] key = new byte[SignatureSize];
        try
        {
            return await transaction.FindNewestCookieKeyAsync(cancellationToken).ConfigureAwait(false) is not { } stored ||
                secrets.TryDecrypt(stored.SealedKey, key, "cookie:" + stored.Id);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal async ValueTask<string?> OpenAsync(IAccessTransaction transaction, string? value, byte purpose,
        CancellationToken cancellationToken)
    {
        byte[] payload = new byte[WireSize];
        if (!AccessTokens.Decode(value, payload) || !payload.AsSpan(TokenEnd).ContainsAnyExcept((byte)0))
            return null;

        string id = Convert.ToHexString(payload.AsSpan(0, KeyIdSize));
        if (await transaction.FindCookieKeyAsync(id, cancellationToken).ConfigureAwait(false) is not { } stored)
            return null;

        return Verify(stored, payload, purpose);
    }

    private static IssuedCookie? Issue(ReadOnlySpan<byte> key, string id, byte purpose)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        if (!AccessTokens.Decode(id, payload[..KeyIdSize]))
            return null;

        Span<byte> number = payload[KeyIdSize..TokenEnd];
        RandomNumberGenerator.Fill(number);
        Sign(key, purpose, payload[..TokenEnd], payload[TokenEnd..]);
        return new IssuedCookie(Convert.ToHexString(payload), AccessTokens.Digest(number));
    }

    private string? Verify(CookieSigningKey stored, ReadOnlySpan<byte> payload, byte purpose)
    {
        Span<byte> key = stackalloc byte[SignatureSize];
        try
        {
            if (!secrets.TryDecrypt(stored.SealedKey, key, "cookie:" + stored.Id))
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
