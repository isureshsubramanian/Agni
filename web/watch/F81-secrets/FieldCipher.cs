using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace AgniWatch;

internal sealed record FieldReadKey(int Number, SecretEntry Secret);

[DebuggerDisplay(Secret.Removed)]
internal sealed class FieldCipher
{
    private const char Version = 'A';
    private const int NumberBytes = sizeof(int);
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int HeaderBytes = NumberBytes + NonceBytes + TagBytes;
    private const int KeyBytes = 32;
    internal const int KeyTextLength = (KeyBytes + 2) / 3 * 4;
    private const int MostFieldBytes = 1024 * 1024;
    private const int MostText = 1 + ((MostFieldBytes + HeaderBytes + 2) / 3 * 4);
    private const string Refused = "The encrypted field could not be opened. Check its purpose and which keys are available.";

    private readonly int currentNumber;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Dictionary<int, byte[]> keys = [];

    internal static int StoredLimit(int bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        return 1 + ((Math.Min(bytes, MostFieldBytes) + HeaderBytes + 2) / 3 * 4);
    }

    public FieldCipher(int number, SecretEntry current, IReadOnlyList<FieldReadKey> old)
    {
        currentNumber = number;
        try
        {
            Add(number, current);
            foreach (FieldReadKey prior in old)
            {
                Add(prior.Number, prior.Secret);
            }
        }
        catch
        {
            Clear();
            throw;
        }
    }

    internal void Clear()
    {
        foreach (byte[] key in keys.Values)
        {
            CryptographicOperations.ZeroMemory(key);
        }

        keys.Clear();
    }

    internal void CheckReplacement(FieldCipher replacement)
    {
        foreach ((int number, byte[] key) in keys)
        {
            foreach ((int nextNumber, byte[] nextKey) in replacement.keys)
            {
                if ((number == nextNumber) != CryptographicOperations.FixedTimeEquals(key, nextKey))
                {
                    throw new SecretProblem("Keep each live field key with its original number. Give a new key a new number.");
                }
            }
        }
    }

    public string Seal(string purpose, SecretValue value)
    {
        if (!IsPurpose(purpose) || value is null || value.Reveal().Length > MostFieldBytes)
        {
            throw new SecretProblem("The field could not be encrypted. Check its purpose and size.");
        }

        byte[]? plain = null;
        try
        {
            plain = SecretEntry.Utf8.GetBytes(value.Reveal());
            if (plain.Length > MostFieldBytes)
            {
                throw new SecretProblem("The field could not be encrypted. Check its purpose and size.");
            }

            byte[] packed = new byte[HeaderBytes + plain.Length];
            BinaryPrimitives.WriteInt32BigEndian(packed, currentNumber);
            Span<byte> nonce = packed.AsSpan(NumberBytes, NonceBytes);
            RandomNumberGenerator.Fill(nonce);
            using AesGcm cipher = new(keys[currentNumber], TagBytes);
            cipher.Encrypt(nonce, plain, packed.AsSpan(HeaderBytes), packed.AsSpan(NumberBytes + NonceBytes, TagBytes),
                AssociatedData(packed, purpose));
            return Version + Convert.ToBase64String(packed);
        }
        catch (Exception problem) when (problem is CryptographicException or EncoderFallbackException or PlatformNotSupportedException)
        {
            throw new SecretProblem("The field could not be encrypted. Check the text and encryption support on this computer.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public bool TryOpen(string purpose, string text, [NotNullWhen(true)] out SecretValue? value,
        [NotNullWhen(false)] out string? problem)
    {
        value = null;
        problem = Refused;
        if (!IsPurpose(purpose) || text is not { Length: > 1 and <= MostText } || text[0] != Version)
        {
            return false;
        }

        byte[]? plain = null;
        try
        {
            byte[] packed = Convert.FromBase64String(text[1..]);
            if (packed.Length < HeaderBytes || packed.Length > HeaderBytes + MostFieldBytes
                || !text.AsSpan(1).SequenceEqual(Convert.ToBase64String(packed))
                || !keys.TryGetValue(BinaryPrimitives.ReadInt32BigEndian(packed), out byte[]? key))
            {
                return false;
            }

            plain = new byte[packed.Length - HeaderBytes];
            using AesGcm cipher = new(key, TagBytes);
            cipher.Decrypt(packed.AsSpan(NumberBytes, NonceBytes), packed.AsSpan(HeaderBytes),
                packed.AsSpan(NumberBytes + NonceBytes, TagBytes), plain, AssociatedData(packed, purpose));
            value = new SecretValue(SecretEntry.Utf8.GetString(plain));
            problem = null;
            return true;
        }
        catch (Exception error) when (error is FormatException or CryptographicException or DecoderFallbackException or PlatformNotSupportedException)
        {
            value = null;
            problem = Refused;
            return false;
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private void Add(int number, SecretEntry entry)
    {
        byte[] key = new byte[KeyBytes];
        string? text = entry?.Current.Reveal();
        if (number > 0 && text is { Length: KeyTextLength } && Convert.TryFromBase64String(text, key, out int count)
            && count == KeyBytes && Convert.ToBase64String(key) == text
            && !keys.Values.Any(prior => CryptographicOperations.FixedTimeEquals(prior, key))
            && keys.TryAdd(number, key))
        {
            return;
        }

        CryptographicOperations.ZeroMemory(key);
        throw new SecretProblem("A field encryption key or number is invalid or repeated. Use distinct positive numbers and distinct 32-byte keys in base64.");
    }

    private static bool IsPurpose(string purpose) => purpose is { Length: > 0 and <= 160 }
        && purpose.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':');

    private static byte[] AssociatedData(ReadOnlySpan<byte> packed, string purpose)
    {
        byte[] data = new byte[1 + NumberBytes + purpose.Length];
        data[0] = (byte)Version;
        packed[..NumberBytes].CopyTo(data.AsSpan(1));
        Encoding.ASCII.GetBytes(purpose, data.AsSpan(1 + NumberBytes));
        return data;
    }

    public override string ToString() => Secret.Removed;
}
