using System.Security.Cryptography;
using Agni.Kernel;

namespace Agni.Cache;

public sealed class FolderCertificateStore : ICertificateStore
{
    private const int MaxTextBytes = 3 * ProofKernel.MaxCertificateChars;

    private readonly string folder;

    public FolderCertificateStore(string folder)
    {
        this.folder = Path.GetFullPath(folder);
    }

    public string? Read(CacheKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        string path = EntryPath(key);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            int length = reader.ReadInt32();
            if (length < 0 || length > MaxTextBytes || stream.Length - stream.Position != SHA256.HashSizeInBytes + length)
            {
                return null;
            }

            byte[] sha256 = reader.ReadBytes(SHA256.HashSizeInBytes);
            byte[] text = reader.ReadBytes(length);
            return new CertificateEntry(length, sha256, text).Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(CacheKey key, string certificate)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(certificate);
        if (certificate.Length > ProofKernel.MaxCertificateChars)
        {
            return;
        }

        CertificateEntry entry = CertificateEntry.Create(certificate);
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            Directory.CreateDirectory(folder);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new BinaryWriter(stream))
            {
                created = true;
                writer.Write(entry.Length);
                writer.Write(entry.Sha256);
                writer.Write(entry.Text);
            }

            File.Move(temp, EntryPath(key), overwrite: true);
            created = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private string EntryPath(CacheKey key) => Path.Combine(folder, key.Hex + ".cert");
}
