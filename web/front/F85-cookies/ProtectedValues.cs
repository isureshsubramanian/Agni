using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AgniWeb.Front;

internal sealed class ProtectedValues : IDisposable
{
    public const int KeyBytes = KeyRing.KeyBytes;
    public const int MaxPlaintextBytes = 2_048;

    private const byte FormatVersion = 1;
    private const int KeyIdBytes = KeyRing.KeyIdBytes;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int HeaderBytes = 1 + KeyIdBytes + NonceBytes + TagBytes;
    private const int ExpiryBytes = 8;

    private static readonly byte[] DomainSeparator = "agniweb.cookie.v1\0"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly KeyRing keys;
    private readonly TimeProvider time;

    public ProtectedValues(ReadOnlySpan<byte> currentKey, IEnumerable<byte[]>? previousKeys = null, TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        keys = new KeyRing(currentKey, previousKeys, DomainSeparator);
    }

    public string Protect(string cookieName, string value, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrEmpty(cookieName);
        ArgumentNullException.ThrowIfNull(value);
        if (!CookieAlphabet.IsValidName(cookieName))
        {
            throw new ArgumentException("Cookie name must start with '__Host-' and use only A-Z, a-z, 0-9, '-', and '_'.", nameof(cookieName));
        }

        if (lifetime <= TimeSpan.Zero || lifetime > CookieAlphabet.MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Cookie lifetime must be positive and at most 365 days.");
        }

        int valueBytesCount = Encoding.UTF8.GetByteCount(value);
        if (valueBytesCount > MaxPlaintextBytes)
        {
            throw new ArgumentException($"Protected value exceeds the {MaxPlaintextBytes}-byte limit.", nameof(value));
        }

        DateTimeOffset expiresAt = time.GetUtcNow().Add(lifetime);
        long expiresMs = expiresAt.ToUnixTimeMilliseconds();

        byte[] plaintext = new byte[ExpiryBytes + valueBytesCount];
        BinaryPrimitives.WriteInt64BigEndian(plaintext.AsSpan(0, ExpiryBytes), expiresMs);
        Encoding.UTF8.GetBytes(value, plaintext.AsSpan(ExpiryBytes));

        byte[] output = new byte[HeaderBytes + plaintext.Length];
        output[0] = FormatVersion;
        keys.CurrentId.CopyTo(output.AsSpan(1, KeyIdBytes));
        Span<byte> nonce = output.AsSpan(1 + KeyIdBytes, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        Span<byte> tag = output.AsSpan(1 + KeyIdBytes + NonceBytes, TagBytes);
        Span<byte> ciphertext = output.AsSpan(HeaderBytes);

        byte[] aad = BuildAssociatedData(cookieName, output.AsSpan(0, 1 + KeyIdBytes));
        try
        {
            using AesGcm aes = new(keys.CurrentKey, TagBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        return Base64Url.EncodeToString(output);
    }

    public bool TryUnprotect(string cookieName, string? token, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrEmpty(cookieName) || string.IsNullOrEmpty(token) || token.Length > CookieAlphabet.MaxCookieBytes || !CookieAlphabet.IsValidName(cookieName))
        {
            return false;
        }

        byte[] buffer = new byte[Base64Url.GetMaxDecodedLength(token.Length)];
        if (!CookieAlphabet.TryDecodeBase64Url(token, buffer, out int bytesWritten) || bytesWritten < HeaderBytes + ExpiryBytes)
        {
            return false;
        }

        ReadOnlySpan<byte> data = buffer.AsSpan(0, bytesWritten);
        if (data[0] != FormatVersion)
        {
            return false;
        }

        if (keys.FindKey(data.Slice(1, KeyIdBytes)) is not { } key)
        {
            return false;
        }

        ReadOnlySpan<byte> nonce = data.Slice(1 + KeyIdBytes, NonceBytes);
        ReadOnlySpan<byte> tag = data.Slice(1 + KeyIdBytes + NonceBytes, TagBytes);
        ReadOnlySpan<byte> ciphertext = data[HeaderBytes..];
        byte[] plaintext = new byte[ciphertext.Length];
        byte[] aad = BuildAssociatedData(cookieName, data[..(1 + KeyIdBytes)]);

        try
        {
            using AesGcm aes = new(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            long expiresMs = BinaryPrimitives.ReadInt64BigEndian(plaintext.AsSpan(0, ExpiryBytes));
            long nowMs = time.GetUtcNow().ToUnixTimeMilliseconds();
            if (nowMs >= expiresMs)
            {
                return false;
            }

            value = StrictUtf8.GetString(plaintext.AsSpan(ExpiryBytes));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void Dispose() => keys.Dispose();

    private static byte[] BuildAssociatedData(string cookieName, ReadOnlySpan<byte> headerPrefix)
    {
        int nameBytes = Encoding.UTF8.GetByteCount(cookieName);
        byte[] aad = new byte[DomainSeparator.Length + headerPrefix.Length + nameBytes];
        DomainSeparator.CopyTo(aad, 0);
        headerPrefix.CopyTo(aad.AsSpan(DomainSeparator.Length));
        Encoding.UTF8.GetBytes(cookieName, aad.AsSpan(DomainSeparator.Length + headerPrefix.Length));
        return aad;
    }
}
