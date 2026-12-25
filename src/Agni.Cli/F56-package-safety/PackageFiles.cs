using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace Agni.Cli;

internal sealed class PackageFiles : IDisposable
{
    private static readonly HashSet<string> BuildFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "buildCrossTargeting", "buildMultiTargeting", "buildTransitive", "tools", "analyzers", "sdk", "content", "contentFiles",
    };

    private static readonly HashSet<string> BuildExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".props", ".targets", ".tasks", ".proj", ".rsp", ".ps1", ".psm1", ".psd1", ".sh", ".bash", ".bat", ".cmd", ".vbs", ".exe",
    };

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> _buildFiles = [];

    private PackageFiles(ZipArchive archive) => _archive = archive;

    public IReadOnlyList<string> BuildFiles => _buildFiles;

    public PackageLicense License { get; private set; } = new("Unknown");

    public static async Task<PackageFiles> ReadAsync(RestoredPackage package, CancellationToken cancellationToken)
    {
        var files = new PackageFiles(await ZipFile.OpenReadAsync(package.Archive, cancellationToken).ConfigureAwait(false));
        try
        {
            foreach (ZipArchiveEntry entry in files._archive.Entries)
            {
                string path = Uri.UnescapeDataString(entry.FullName).Replace('\\', '/');
                string[] parts = path.TrimEnd('/').Split('/');
                if (parts.Any(static part => part.Length == 0 || part.EndsWith(' ') || part.EndsWith('.') || part.Contains(':')))
                {
                    throw new InvalidDataException($"Invalid package path '{entry.FullName}'.");
                }

                if (path.EndsWith('/'))
                {
                    continue;
                }

                if (BuildFolders.Contains(parts[0]) || BuildExtensions.Contains(Path.GetExtension(path.TrimEnd(' ', '.'))))
                {
                    if (parts[^1] != "_._")
                    {
                        files._buildFiles.Add(path);
                    }
                }

                if (!files._entries.TryAdd(path, entry))
                {
                    throw new InvalidDataException($"Duplicate package path '{path}'.");
                }
            }

            await files.ReadLicenseAsync(cancellationToken).ConfigureAwait(false);
            await files.CheckAssetsAsync(package, cancellationToken).ConfigureAwait(false);
            return files;
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    private async Task ReadLicenseAsync(CancellationToken cancellationToken)
    {
        ZipArchiveEntry[] manifests = [.. _entries.Where(static entry =>
            !entry.Key.Contains('/') && entry.Key.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).Select(static entry => entry.Value)];
        if (manifests.Length != 1)
        {
            throw new InvalidDataException("Expected one root .nuspec manifest.");
        }

        await using Stream stream = await manifests[0].OpenAsync(cancellationToken).ConfigureAwait(false);
        using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit });
        XDocument manifest = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        XElement metadata = manifest.Root?.Elements().SingleOrDefault(static element => element.Name.LocalName == "metadata")
            ?? throw new InvalidDataException("The .nuspec has no package metadata.");
        XElement? license = metadata.Elements().FirstOrDefault(static element => element.Name.LocalName == "license");
        string? value = license?.Value.Trim();
        if (value is { Length: > 0 } && (string?)license!.Attribute("type") == "expression")
        {
            License = new PackageLicense(value, Expression: true);
            return;
        }

        if (value is { Length: > 0 } && (string?)license!.Attribute("type") == "file")
        {
            string path = value.Replace('\\', '/');
            if (!_entries.TryGetValue(path, out ZipArchiveEntry? text) || text.Length > 1024 * 1024)
            {
                License = new PackageLicense(path);
                return;
            }

            byte[] bytes = new byte[text.Length];
            await using Stream contents = await text.OpenAsync(cancellationToken).ConfigureAwait(false);
            await contents.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            License = new PackageLicense(path, Text: Convert.ToBase64String(bytes));
            return;
        }

        string? url = metadata.Elements().FirstOrDefault(static element => element.Name.LocalName == "licenseUrl")?.Value.Trim();
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https")
        {
            License = new PackageLicense(address.AbsoluteUri, Url: address.AbsoluteUri);
        }
    }

    private async Task CheckAssetsAsync(RestoredPackage package, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(package.Archive)!;
        IEnumerable<string> assets = package.References.Concat(package.Runtime).Concat(package.Assets.Select(static asset => asset.Source));
        foreach (string asset in assets.Distinct(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(folder, asset).Replace('\\', '/');
            if (!_entries.TryGetValue(relative, out ZipArchiveEntry? entry))
            {
                throw new InvalidDataException($"The restored asset '{relative}' is absent from the package.");
            }

            await using var extracted = new FileStream(asset, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using Stream original = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            byte[] actual = await SHA512.HashDataAsync(extracted, cancellationToken).ConfigureAwait(false);
            byte[] expected = await SHA512.HashDataAsync(original, cancellationToken).ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(expected))
            {
                throw new InvalidDataException($"The restored asset '{relative}' differs from the package.");
            }
        }
    }

    public void Dispose() => _archive.Dispose();
}
