using System.Security.Cryptography;
using System.Text;
using WebStaticFile = Agni.Runtime.WebStaticFile;

namespace Agni.Semantics;

internal sealed class StaticFolderScan
{
    public const int MostFiles = 10_000;

    public const long MostBytes = 100_000_000;

    private const int LongestName = 255;

    private const int LongestAddress = 2048;

    private readonly List<StaticFileEntry> _files = [];
    private readonly List<string> _leftOut = [];
    private long _bytes;

    private StaticFolderScan(string folder, string address)
    {
        Folder = folder;
        Address = address;
    }

    public string Folder { get; }

    public string Address { get; }

    public IReadOnlyList<StaticFileEntry> Files => _files;

    public IReadOnlyList<string> LeftOut => _leftOut;

    public string? Problem { get; private set; }

    public static StaticFolderScan Read(string root, string relative, string address, CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative));
        var scan = new StaticFolderScan(full, address);
        try
        {
            scan.Problem = FolderProblem(root, relative);
            if (scan.Problem is null)
            {
                scan.Walk(cancellationToken);
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            scan.Problem = "it could not be read: " + problem.Message;
        }

        return scan;
    }

    private static string? FolderProblem(string root, string relative)
    {
        string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (string piece in relative.Split('/'))
        {
            current = Path.Combine(current, piece);
            var info = new DirectoryInfo(current);
            if (!info.Exists)
            {
                return File.Exists(current) ? "'" + piece + "' is a file, not a folder" : "it does not exist beside agni.toml";
            }

            if (!info.Parent!.EnumerateDirectories().Any(entry => string.Equals(entry.Name, piece, StringComparison.Ordinal)))
            {
                return "no folder is named exactly '" + piece + "'; write its name as it is on disk, with the same capitals";
            }

            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return "'" + piece + "' is a link to another folder; name the real folder";
            }
        }

        return null;
    }

    private void Walk(CancellationToken cancellationToken)
    {
        var waiting = new Stack<(DirectoryInfo Folder, string Shown)>();
        waiting.Push((new DirectoryInfo(Folder), string.Empty));
        while (waiting.TryPop(out (DirectoryInfo Folder, string Shown) next))
        {
            foreach (FileSystemInfo entry in next.Folder.EnumerateFileSystemInfos().OrderBy(static e => e.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string shown = next.Shown.Length == 0 ? entry.Name : next.Shown + "/" + entry.Name;
                string? reason = entry.Name.StartsWith('.') ? "hidden"
                    : entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ? "a link"
                    : !IsServedName(entry.Name) ? "its name has other characters than ASCII letters, digits and - _ . ~"
                    : IsUploadName(entry.Name) ? "a kept upload; keep the folder of WEB_FILES outside the folders that are served"
                    : null;
                if (reason is not null)
                {
                    _leftOut.Add(shown + " (" + reason + ")");
                    continue;
                }

                if (entry is DirectoryInfo folder)
                {
                    waiting.Push((folder, shown));
                    continue;
                }

                if (entry is FileInfo file && !Add(file, shown))
                {
                    return;
                }
            }
        }

        _files.Sort(static (a, b) => string.CompareOrdinal(a.Address, b.Address));
    }

    private bool Add(FileInfo file, string shown)
    {
        string address = (Address == "/" ? string.Empty : Address) + "/" + shown;
        if (address.Length > LongestAddress)
        {
            _leftOut.Add(shown + " (its address is longer than 2048 characters)");
            return true;
        }

        _bytes += file.Length;
        if (_files.Count >= MostFiles || _bytes > MostBytes)
        {
            Problem = "it holds more than 10000 files or more than 100 MB; serve large files with Download instead";
            return false;
        }

        using FileStream content = file.OpenRead();
        (long length, string hash, string parts) = Hashes(content);
        _files.Add(new StaticFileEntry(address, shown, length, StaticContentTypes.Of(file.Name), hash, parts));
        return true;
    }

    private static (long Length, string Hash, string Parts) Hashes(FileStream content)
    {
        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var parts = new StringBuilder();
        byte[] part = new byte[WebStaticFile.PartSize];
        long length = 0;
        int count;
        while ((count = content.ReadAtLeast(part, part.Length, throwOnEndOfStream: false)) > 0)
        {
            whole.AppendData(part, 0, count);
            parts.Append(Convert.ToHexStringLower(SHA256.HashData(part.AsSpan(0, count))));
            length += count;
        }

        return (length, Convert.ToHexStringLower(whole.GetHashAndReset()), length > part.Length ? parts.ToString() : string.Empty);
    }

    private static bool IsUploadName(string name)
    {
        string plain = name.EndsWith(".png", StringComparison.Ordinal) || name.EndsWith(".jpg", StringComparison.Ordinal) ? name[..^4] : name;
        return (plain.Length == 32 && plain.All(char.IsAsciiHexDigitUpper))
            || (name.Length == 27 && name.StartsWith("up-", StringComparison.Ordinal) && name[3..].All(char.IsAsciiHexDigitUpper));
    }

    private static bool IsServedName(string name) =>
        name.Length is > 0 and <= LongestName && name is not ("." or "..") && !name.EndsWith('.')
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~');
}
