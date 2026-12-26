using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Agni.Web.Access;

internal sealed class PuzzleMaker(byte[] key)
{
    internal const int Seconds = 120;
    private const int RandomSize = 16;
    private const int HeadSize = sizeof(long) + 2 + RandomSize;
    private const int SignatureSize = 24;
    private const int WireSize = HeadSize + SignatureSize;
    private const int LongestNumber = 16;

    internal SignInPuzzle Create(string account, int bits, int parts, DateTimeOffset now)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        BinaryPrimitives.WriteInt64BigEndian(payload, AccessTime.Stored(now.AddSeconds(Seconds)));
        payload[sizeof(long)] = (byte)bits;
        payload[sizeof(long) + 1] = (byte)parts;
        RandomNumberGenerator.Fill(payload[(HeadSize - RandomSize)..HeadSize]);
        Sign(account, payload[..HeadSize], payload[HeadSize..]);
        return new SignInPuzzle(Convert.ToHexString(payload), bits, parts, Seconds);
    }

    internal SolvedPuzzle? Check(string account, string? puzzle, string? solution, DateTimeOffset now)
    {
        Span<byte> payload = stackalloc byte[WireSize];
        if (solution is null || !AccessTokens.Decode(puzzle, payload))
            return null;

        DateTimeOffset expires = AccessTime.Read(Math.Clamp(BinaryPrimitives.ReadInt64BigEndian(payload), 0, AccessTime.Stored(DateTimeOffset.MaxValue)));
        Span<byte> expected = stackalloc byte[SignatureSize];
        Sign(account, payload[..HeadSize], expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, payload[HeadSize..]) || expires <= now)
            return null;

        return IsSolved(Convert.ToHexString(payload), payload[sizeof(long)], payload[sizeof(long) + 1], solution)
            ? new SolvedPuzzle("puzzle:" + AccessTokens.Digest(payload), expires)
            : null;
    }

    internal static bool Fits(string puzzle, int part, ReadOnlySpan<char> number, int bits)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{puzzle}.{part}.{number}")), hash);
        return BitOperations.LeadingZeroCount(BinaryPrimitives.ReadUInt32BigEndian(hash)) >= bits;
    }

    private static bool IsSolved(string puzzle, int bits, int parts, string solution)
    {
        if (solution.Length > parts * (LongestNumber + 1))
            return false;

        int part = 0;
        foreach (Range range in solution.AsSpan().Split('-'))
        {
            ReadOnlySpan<char> number = solution.AsSpan()[range];
            if (part >= parts || number.Length is 0 or > LongestNumber || number.ContainsAnyExceptInRange('0', '9') || !Fits(puzzle, part, number, bits))
                return false;

            part++;
        }

        return part == parts;
    }

    private void Sign(string account, ReadOnlySpan<byte> head, Span<byte> signature)
    {
        Span<byte> message = stackalloc byte[HeadSize + HMACSHA256.HashSizeInBytes];
        head.CopyTo(message);
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("address:" + account), message[HeadSize..]);
        Span<byte> whole = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, message, whole);
        whole[..SignatureSize].CopyTo(signature);
    }
}
