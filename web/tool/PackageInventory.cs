using System.Text;
using System.Text.RegularExpressions;
using AgniWatch;

namespace AgniWeb.Tool;

internal sealed record PackagePart(string Name, string Version, string Content);

internal static partial class PackageInventory
{
    private const string Unreadable = "The package list in agni.lock is invalid. Check the project with agni before building.";
    private const string Missing = "This program does not use the package agniweb, so agni build is enough for it.";
    private static readonly UTF8Encoding Strict = new(false, true);

    internal static string ProjectFolder(string folder)
    {
        string? project = folder;
        while (project is not null && !File.Exists(Path.Combine(project, "agni.toml")))
        {
            project = Path.GetDirectoryName(project);
        }

        return project ?? folder;
    }

    internal static async Task<IReadOnlyList<PackagePart>> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(ProjectFolder(folder), "agni.lock");
        try
        {
            byte[] bytes = await ReadRecordAsync(path, Unreadable, privateFile: false, cancellationToken).ConfigureAwait(false);
            return Parse(Strict.GetString(bytes), cancellationToken);
        }
        catch (FileNotFoundException)
        {
            throw new NotBuiltException(Missing);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new NotBuiltException(Unreadable, error);
        }
    }

    internal static async Task<byte[]> ReadRecordAsync(string path, string error, bool privateFile, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
        {
            throw new NotBuiltException(error);
        }

        await using FileStream file = privateFile ? SecretFileHandle.Open(path)
            : OperatingSystem.IsWindows() ? new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan) : SecretFileHandle.OpenUnix(path);
        if (!file.CanSeek || file.Length > Frame.Most)
        {
            throw new NotBuiltException(error);
        }

        byte[] bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return file.Length == bytes.Length ? bytes : throw new NotBuiltException(error);
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<PackagePart> Parse(string text, CancellationToken cancellationToken)
    {
        SortedDictionary<string, PackagePart> packages = new(StringComparer.OrdinalIgnoreCase);
        foreach (ReadOnlySpan<char> line in text.AsSpan().TrimStart('\uFEFF').EnumerateLines())
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<char> row = line.Trim(" \t");
            if (row.IsEmpty || row[0] == '#')
            {
                continue;
            }

            string[] parts = row.ToString().Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !NamePattern().IsMatch(parts[0]) || !ExactVersion().IsMatch(parts[1]) || !ValidHash(parts[2]))
            {
                throw new NotBuiltException(Unreadable);
            }

            if (!packages.TryAdd(parts[0], new(parts[0], parts[1], parts[2])))
            {
                throw new NotBuiltException("Each package must have one exact version in agni.lock.");
            }
        }

        if (!packages.TryGetValue("Agni.Web.Wire", out PackagePart? wire))
        {
            throw new NotBuiltException(Missing);
        }

        if (wire.Version != LibraryVersion.Text)
        {
            throw new NotBuiltException($"The program uses Agni.Web {wire.Version}, and this command is version {LibraryVersion.Text}. Both must be the same: dotnet tool update --global AgniWeb.Tool --version {wire.Version}");
        }

        return Array.AsReadOnly(packages.Values.ToArray());
    }

    private static bool ValidHash(string value)
    {
        const string prefix = "sha512-";
        Span<byte> bytes = stackalloc byte[64];
        return value.Length == prefix.Length + 88 && value.StartsWith(prefix, StringComparison.Ordinal)
            && Convert.TryFromBase64Chars(value.AsSpan(prefix.Length), bytes, out int written) && written == bytes.Length;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\A(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExactVersion();
}
