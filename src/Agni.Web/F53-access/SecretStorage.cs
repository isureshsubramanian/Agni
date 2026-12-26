using System.Security.Cryptography;
using System.Text;

namespace Agni.Web.Access;

internal sealed class SecretStorage
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = NonceSize + TagSize;
    private readonly byte[] _master;

    internal SecretStorage(ReadOnlySpan<byte> master)
    {
        if (master.Length != 32)
            throw new ArgumentException("A 32-byte master key is required.", nameof(master));

        _master = master.ToArray();
    }

    internal byte[] Derive(string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, _master, 32, info: Encoding.UTF8.GetBytes(purpose));

    internal string Encrypt(ReadOnlySpan<byte> secret, string purpose)
    {
        var envelope = new byte[HeaderSize + secret.Length];
        RandomNumberGenerator.Fill(envelope.AsSpan(0, NonceSize));
        using var cipher = new AesGcm(_master, TagSize);
        cipher.Encrypt(envelope.AsSpan(0, NonceSize), secret, envelope.AsSpan(HeaderSize),
            envelope.AsSpan(NonceSize, TagSize), Encoding.UTF8.GetBytes(purpose));
        return Convert.ToBase64String(envelope);
    }

    internal bool TryDecrypt(string sealedSecret, Span<byte> secret, string purpose)
    {
        Span<byte> envelope = stackalloc byte[HeaderSize + secret.Length];
        if (!Convert.TryFromBase64String(sealedSecret, envelope, out int written) || written != envelope.Length)
            return false;

        try
        {
            using var cipher = new AesGcm(_master, TagSize);
            cipher.Decrypt(envelope[..NonceSize], envelope[HeaderSize..], envelope.Slice(NonceSize, TagSize),
                secret, Encoding.UTF8.GetBytes(purpose));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
