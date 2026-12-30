using System.Security.Cryptography;

namespace AgniWeb.Front;

internal sealed class KeyRing : IDisposable
{
    public const int KeyBytes = 32;
    public const int KeyIdBytes = 8;

    private readonly byte[] idDomain;
    private readonly KeyMaterial current;
    private readonly KeyMaterial[] allKeys;
    private bool disposed;

    public KeyRing(ReadOnlySpan<byte> currentKey, IEnumerable<byte[]>? previousKeys, byte[] idDomain)
    {
        ArgumentNullException.ThrowIfNull(idDomain);
        this.idDomain = idDomain;
        current = CreateKey(currentKey);
        List<KeyMaterial> keys = [current];
        if (previousKeys is not null)
        {
            foreach (byte[] key in previousKeys)
            {
                ArgumentNullException.ThrowIfNull(key);
                keys.Add(CreateKey(key));
            }
        }

        allKeys = [.. keys];
    }

    public ReadOnlySpan<byte> CurrentId
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return current.Id;
        }
    }

    public byte[] CurrentKey
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return current.Key;
        }
    }

    public byte[]? FindKey(ReadOnlySpan<byte> keyId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        byte[]? found = null;
        foreach (KeyMaterial candidate in allKeys)
        {
            if (CryptographicOperations.FixedTimeEquals(candidate.Id, keyId))
            {
                found = candidate.Key;
            }
        }

        return found;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (KeyMaterial material in allKeys)
        {
            CryptographicOperations.ZeroMemory(material.Key);
            CryptographicOperations.ZeroMemory(material.Id);
        }
    }

    private KeyMaterial CreateKey(ReadOnlySpan<byte> rawKey)
    {
        if (rawKey.Length != KeyBytes)
        {
            throw new ArgumentException($"Protection key must be {KeyBytes} bytes.", nameof(rawKey));
        }

        byte[] key = rawKey.ToArray();
        byte[] idInput = new byte[idDomain.Length + KeyBytes];
        idDomain.CopyTo(idInput, 0);
        key.CopyTo(idInput, idDomain.Length);
        byte[] hash = SHA256.HashData(idInput);
        CryptographicOperations.ZeroMemory(idInput);
        return new KeyMaterial(hash.AsSpan(0, KeyIdBytes).ToArray(), key);
    }

    private sealed record KeyMaterial(byte[] Id, byte[] Key);
}
