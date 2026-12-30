using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class FormProtection : IDisposable
{
    public const int KeyBytes = KeyRing.KeyBytes;
    public static TimeSpan MaxLifetime { get; } = TimeSpan.FromDays(1);

    private const byte FormatVersion = 1;
    private const int KeyIdBytes = KeyRing.KeyIdBytes;
    private const int ExpiryBytes = 8;
    private const int NonceBytes = 16;
    private const int TagBytes = 32;
    private const int TokenBytes = 1 + KeyIdBytes + ExpiryBytes + NonceBytes + TagBytes;

    private static readonly int EncodedTokenLength = Base64Url.GetEncodedLength(TokenBytes);
    private static readonly byte[] KeyIdDomain = "agniweb.form.keyid.v1\0"u8.ToArray();
    private static readonly byte[] MacDomain = "agniweb.form.v1\0"u8.ToArray();

    private readonly KeyRing keys;
    private readonly TimeProvider time;

    public FormProtection(ReadOnlySpan<byte> currentKey, IEnumerable<byte[]>? previousKeys = null, TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        keys = new KeyRing(currentKey, previousKeys, KeyIdDomain);
    }

    public string CreateToken(string sessionId, string formAddress, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(formAddress);
        if (lifetime <= TimeSpan.Zero || lifetime > MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Form token lifetime must be positive and at most 24 hours.");
        }

        byte[] raw = new byte[TokenBytes];
        raw[0] = FormatVersion;
        keys.CurrentId.CopyTo(raw.AsSpan(1, KeyIdBytes));
        long expiresMs = time.GetUtcNow().Add(lifetime).ToUnixTimeMilliseconds();
        BinaryPrimitives.WriteInt64BigEndian(raw.AsSpan(1 + KeyIdBytes, ExpiryBytes), expiresMs);
        RandomNumberGenerator.Fill(raw.AsSpan(1 + KeyIdBytes + ExpiryBytes, NonceBytes));
        ComputeTag(keys.CurrentKey, raw.AsSpan(0, 1 + KeyIdBytes + ExpiryBytes + NonceBytes), sessionId, formAddress, raw.AsSpan(TokenBytes - TagBytes, TagBytes));
        return Base64Url.EncodeToString(raw);
    }

    public bool VerifyToken(string? token, string? sessionId, string formAddress)
    {
        if (string.IsNullOrEmpty(token) || token.Length != EncodedTokenLength || string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(formAddress))
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[TokenBytes];
        if (!CookieAlphabet.TryDecodeBase64Url(token, raw, out int bytesWritten) || bytesWritten != TokenBytes || raw[0] != FormatVersion)
        {
            return false;
        }

        if (keys.FindKey(raw.Slice(1, KeyIdBytes)) is not { } key)
        {
            return false;
        }

        Span<byte> expectedTag = stackalloc byte[TagBytes];
        ComputeTag(key, raw[..(TokenBytes - TagBytes)], sessionId, formAddress, expectedTag);
        bool signatureValid = CryptographicOperations.FixedTimeEquals(expectedTag, raw.Slice(TokenBytes - TagBytes, TagBytes));
        long expiresMs = BinaryPrimitives.ReadInt64BigEndian(raw.Slice(1 + KeyIdBytes, ExpiryBytes));
        bool notExpired = time.GetUtcNow().ToUnixTimeMilliseconds() < expiresMs;
        return signatureValid && notExpired;
    }

    public Refusal? Judge(HttpRequest request, int port, string? token, string? sessionId, string formAddress)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (BrowserProtection.JudgeOrigin(request, port) is { } originRefusal)
        {
            return originRefusal;
        }

        return VerifyToken(token, sessionId, formAddress)
            ? null
            : new Refusal(403, "This form is not valid or has expired. Reload the page and try again.", Events.OtherWebsite, "form token");
    }

    public void Dispose() => keys.Dispose();

    private static void ComputeTag(byte[] key, ReadOnlySpan<byte> prefix, string sessionId, string formAddress, Span<byte> destination)
    {
        Span<byte> sessionHash = stackalloc byte[32];
        byte[] sessionBytes = Encoding.UTF8.GetBytes(sessionId);
        SHA256.HashData(sessionBytes, sessionHash);
        CryptographicOperations.ZeroMemory(sessionBytes);

        int addressBytesCount = Encoding.UTF8.GetByteCount(formAddress);
        int inputLength = MacDomain.Length + prefix.Length + 4 + sessionHash.Length + 4 + addressBytesCount;
        byte[] input = new byte[inputLength];
        int offset = 0;

        MacDomain.CopyTo(input, offset);
        offset += MacDomain.Length;

        prefix.CopyTo(input.AsSpan(offset));
        offset += prefix.Length;

        BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(offset, 4), sessionHash.Length);
        offset += 4;
        sessionHash.CopyTo(input.AsSpan(offset));
        offset += sessionHash.Length;

        BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(offset, 4), addressBytesCount);
        offset += 4;
        Encoding.UTF8.GetBytes(formAddress, input.AsSpan(offset, addressBytesCount));

        HMACSHA256.HashData(key, input, destination);
        CryptographicOperations.ZeroMemory(input);
    }
}
