using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class CertificateFiles(string folder, string certificateName, string? keyName = null, string? password = null)
{
    private const int Largest = 1024 * 1024;

    public async Task<CertificateLoad?> ReadAsync(byte[]? previous, string siteName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        byte[]? certificate = null;
        byte[]? key = null;
        try
        {
            LogFile.CheckReadable(folder);
            certificate = await ReadPrivateAsync(certificateName, cancellationToken).ConfigureAwait(false);
            key = keyName is null ? null : await ReadPrivateAsync(keyName, cancellationToken).ConfigureAwait(false);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(SHA256.HashData(certificate));
            if (key is not null)
            {
                hash.AppendData(SHA256.HashData(key));
            }

            byte[] fingerprint = hash.GetHashAndReset();
            if (previous is not null && fingerprint.AsSpan().SequenceEqual(previous))
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return CertificateLoad.Create(ReadCertificates(certificate, key), fingerprint, siteName, now);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException
            or CryptographicException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new IOException("The HTTPS certificate files could not be used. Check their contents and keep the folder and files private.");
        }
        finally
        {
            if (certificate is not null)
            {
                CryptographicOperations.ZeroMemory(certificate);
            }

            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private X509Certificate2Collection ReadCertificates(byte[] certificate, byte[]? key)
    {
        if (key is null)
        {
            X509KeyStorageFlags storage = OperatingSystem.IsLinux() ? X509KeyStorageFlags.EphemeralKeySet : X509KeyStorageFlags.DefaultKeySet;
            return X509CertificateLoader.LoadPkcs12Collection(certificate, password, storage);
        }

        char[] pem = Encoding.UTF8.GetChars(certificate);
        char[] keyText = Encoding.UTF8.GetChars(key);
        X509Certificate2Collection chain = [];
        try
        {
            using X509Certificate2 leaf = X509Certificate2.CreateFromPem(pem, keyText);
            chain.ImportFromPem(pem);
            chain[0].Dispose();
            chain[0] = CopyForTls(leaf);
            return chain;
        }
        catch
        {
            foreach (X509Certificate2 item in chain)
            {
                item.Dispose();
            }

            throw;
        }
        finally
        {
            Array.Clear(keyText);
            Array.Clear(pem);
        }
    }

    private static X509Certificate2 CopyForTls(X509Certificate2 leaf)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new X509Certificate2(leaf);
        }

        byte[] pfx = leaf.Export(X509ContentType.Pkcs12);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, (string?)null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private async Task<byte[]> ReadPrivateAsync(string name, CancellationToken cancellationToken)
    {
        if (name.Length == 0 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')
            || name.AsSpan().ContainsAny('/', '\\', ':') || name.Any(char.IsControl))
        {
            throw new IOException("Use a file name inside the private HTTPS certificate folder.");
        }

        string path = Path.Combine(folder, name);
        if (new FileInfo(path).Length is <= 0 or > Largest)
        {
            throw new IOException("Use an HTTPS certificate file between 1 byte and 1 MB.");
        }

        await using FileStream file = LogFile.OpenRead(path, FileOptions.Asynchronous);
        if (file.Length is <= 0 or > Largest)
        {
            throw new IOException("Use an HTTPS certificate file between 1 byte and 1 MB.");
        }

        byte[] bytes = new byte[file.Length];
        try
        {
            await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            byte[] extra = new byte[1];
            if (await file.ReadAsync(extra, cancellationToken).ConfigureAwait(false) != 0)
            {
                CryptographicOperations.ZeroMemory(extra);
                throw new IOException("Replace the HTTPS certificate files all at once.");
            }

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }
}
