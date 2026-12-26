using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Agni.Web.Access;

internal sealed class KnownBrowsers(byte[] key)
{
    internal static readonly TimeSpan Life = TimeSpan.FromDays(180);
    private const int RandomSize = 16;
    private const int HeadSize = RandomSize + sizeof(long);
    private const int GuidSize = 16;
    private const int WireSize = HeadSize + HMACSHA256.HashSizeInBytes;

    internal string Create(AccessAccount person, DateTimeOffset now)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        RandomNumberGenerator.Fill(payload[..RandomSize]);
        BinaryPrimitives.WriteInt64BigEndian(payload[RandomSize..], AccessTime.Stored(now + Life));
        Sign(person, payload[..HeadSize], payload[HeadSize..]);
        return Convert.ToHexString(payload);
    }

    internal string? CounterFor(AccessAccount? person, string? mark, DateTimeOffset now)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        if (!AccessTokens.Decode(mark, payload))
            return null;

        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        Sign(person, payload[..HeadSize], expected);
        bool signed = CryptographicOperations.FixedTimeEquals(expected, payload[HeadSize..]);
        return signed && person is not null && BinaryPrimitives.ReadInt64BigEndian(payload[RandomSize..]) > AccessTime.Stored(now)
            ? PasswordAttemptKeys.Browser + AccessTokens.Digest(payload[..RandomSize])
            : null;
    }

    private void Sign(AccessAccount? person, ReadOnlySpan<byte> head, Span<byte> signature)
    {
        Span<byte> message = stackalloc byte[HeadSize + (3 * GuidSize)];
        head.CopyTo(message);
        (person?.Id ?? Guid.Empty).TryWriteBytes(message[HeadSize..]);
        (person?.CredentialVersion ?? Guid.Empty).TryWriteBytes(message[(HeadSize + GuidSize)..]);
        (person?.ChallengeVersion ?? Guid.Empty).TryWriteBytes(message[(HeadSize + (2 * GuidSize))..]);
        HMACSHA256.HashData(key, message, signature);
    }
}
