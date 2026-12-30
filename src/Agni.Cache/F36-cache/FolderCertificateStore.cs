using System.Security.Cryptography;
using Agni.Kernel;

namespace Agni.Cache;

public sealed class FolderCertificateStore : ICertificateStore
{
    private const int MaxTextBytes = 3 * ProofKernel.MaxCertificateChars;

    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    private const string EntryExtension = ".cert";

    private const string TempExtension = ".tmp";

    private static readonly TimeSpan StaleTemp = TimeSpan.FromHours(1);

    private readonly string folder;

    public FolderCertificateStore(string folder)
    {
        this.folder = Path.GetFullPath(folder);
    }

    public string? Read(CacheKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (IsLinked())
        {
            return null;
        }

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
            string? certificate = new CertificateEntry(length, sha256, text).Read();
            if (certificate is not null)
            {
                Touch(path);
            }

            return certificate;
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
        if (certificate.Length > ProofKernel.MaxCertificateChars || IsLinked())
        {
            return;
        }

        CertificateEntry entry = CertificateEntry.Create(certificate);
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + TempExtension);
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

    public string Folder => folder;

    private bool IsLinked() =>
        new DirectoryInfo(folder).LinkTarget is not null
        || (Path.GetDirectoryName(folder) is { } parent && new DirectoryInfo(parent).LinkTarget is not null);

    public void Trim(long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        try
        {
            if (!Directory.Exists(folder) || IsLinked())
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            var entries = new List<FileInfo>();
            long total = 0;
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (string.Equals(file.Extension, TempExtension, StringComparison.Ordinal))
                {
                    if (now - file.LastWriteTimeUtc > StaleTemp)
                    {
                        Delete(file);
                    }
                }
                else if (string.Equals(file.Extension, EntryExtension, StringComparison.Ordinal))
                {
                    entries.Add(file);
                    total += file.Length;
                }
            }

            foreach (FileInfo file in entries.OrderBy(static f => f.LastWriteTimeUtc).ThenBy(static f => f.Name, StringComparer.Ordinal))
            {
                if (total <= maxBytes)
                {
                    break;
                }

                long size = file.Length;
                if (Delete(file))
                {
                    total -= size;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool Delete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string EntryPath(CacheKey key) => Path.Combine(folder, key.Hex + EntryExtension);
}
