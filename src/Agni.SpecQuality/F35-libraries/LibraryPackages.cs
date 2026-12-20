using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Agni.Diagnostics;

namespace Agni.SpecQuality;

public sealed record LibraryPackageFile(string Name, string Text);

public sealed record LibraryPackageDependency(string Id, string Version);

public sealed record LibraryPackageContent(
    string Id,
    string Version,
    string Target,
    IReadOnlyList<LibraryPackageDependency> Dependencies,
    ImmutableArray<byte> Library,
    IReadOnlyList<LibraryPackageFile> Sources,
    IReadOnlyList<LibraryPackageFile> Certificates);

public sealed record LibraryPackage(
    string Id,
    string Version,
    string Target,
    IReadOnlyList<LibraryPackageDependency> Dependencies,
    LibraryContract Contract,
    IReadOnlyList<LibraryPackageFile> Sources,
    IReadOnlyList<LibraryPackageFile> Certificates);

public sealed record LibraryPackageRead(LibraryPackage? Package, IReadOnlyList<string> Problems)
{
    public bool IsValid => Package is not null && Problems.Count == 0;
}

public static class LibraryPackages
{
    public const string SourceFolder = "agni/source/";

    public const string CertificateFolder = "agni/certificates/";

    public const long LargestEntryBytes = 64L * 1024 * 1024;

    public const long LargestPackageBytes = 256L * 1024 * 1024;

    private const int MostEntries = 10_000;

    private static readonly DateTimeOffset FixedTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly XNamespace Nuspec = "http:" + new string('/', 2) + "schemas.microsoft.com/packaging/2013/05/nuspec.xsd";

    public static string FileName(string id, string version) => id + "." + version + ".nupkg";

    public static string LibraryPath(string id, string target) => "lib/" + target + "/" + id + ".dll";

    public static byte[] Write(LibraryPackageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Version);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Target);
        var entries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [content.Id + ".nuspec"] = NuspecBytes(content),
            [LibraryPath(content.Id, content.Target)] = [.. content.Library],
        };
        foreach (LibraryPackageFile source in content.Sources)
        {
            entries.Add(SourceFolder + CheckedName(source.Name), Utf8NoMark.GetBytes(source.Text));
        }

        foreach (LibraryPackageFile certificate in content.Certificates)
        {
            entries.Add(CertificateFolder + CheckedName(certificate.Name), Utf8NoMark.GetBytes(certificate.Text));
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in entries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = FixedTime;
                entry.ExternalAttributes = 0;
                using Stream stream = entry.Open();
                stream.Write(bytes);
            }
        }

        return buffer.ToArray();
    }

    private static string CheckedName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal) || name is "." or "..")
        {
            throw new ArgumentException("A packed file name cannot hold a folder: " + name, nameof(name));
        }

        return name;
    }

    private static byte[] NuspecBytes(LibraryPackageContent content)
    {
        var group = new XElement(Nuspec + "group", new XAttribute("targetFramework", content.Target));
        foreach (LibraryPackageDependency dependency in content.Dependencies)
        {
            group.Add(new XElement(Nuspec + "dependency", new XAttribute("id", dependency.Id), new XAttribute("version", dependency.Version)));
        }

        var document = new XDocument(
            new XElement(Nuspec + "package",
                new XElement(Nuspec + "metadata",
                    new XElement(Nuspec + "id", content.Id),
                    new XElement(Nuspec + "version", content.Version),
                    new XElement(Nuspec + "dependencies", group))));
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = Utf8NoMark, Indent = true, IndentChars = "  ", NewLineChars = "\n", NewLineHandling = NewLineHandling.Replace };
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            document.Save(writer);
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    public static LibraryPackageRead Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length > LargestPackageBytes)
            {
                return Refused("The package '" + path + "' is larger than 256 MB.");
            }

            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Refused("The package '" + path + "' could not be read: " + exception.Message);
        }

        return Read(bytes);
    }

    public static LibraryPackageRead Read(ReadOnlyMemory<byte> package)
    {
        Dictionary<string, byte[]> entries;
        try
        {
            entries = Entries(package);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IOException or ArgumentException)
        {
            return Refused("The package is not a zip file that can be read: " + exception.Message);
        }

        string[] nuspecs = [.. entries.Keys.Where(static n => !n.Contains('/', StringComparison.Ordinal) && n.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))];
        if (nuspecs.Length != 1)
        {
            return Refused(nuspecs.Length == 0 ? "The package has no .nuspec file." : "The package has more than one .nuspec file.");
        }

        (string? id, string? version, string? target, List<LibraryPackageDependency> dependencies, string? problem) = ReadNuspec(entries[nuspecs[0]]);
        if (problem is not null)
        {
            return Refused(problem);
        }

        string libraryPath = LibraryPath(id!, target!);
        if (!entries.TryGetValue(libraryPath, out byte[]? library))
        {
            return Refused("The package has no library " + libraryPath + ".");
        }

        LibraryContractRead contract = LibraryAssemblies.ReadContract(library);
        if (contract.Contract is null || contract.Problems.Count > 0)
        {
            return new LibraryPackageRead(null, contract.Problems);
        }

        var problems = new List<string>();
        List<LibraryPackageFile> sources = Texts(entries, SourceFolder, problems);
        List<LibraryPackageFile> certificates = Texts(entries, CertificateFolder, problems);
        if (sources.Count == 0)
        {
            problems.Add(Code("The package holds no Agni source files under " + SourceFolder + "."));
        }

        if (sources.Any(static s => !s.Name.EndsWith(".agni", StringComparison.Ordinal)))
        {
            problems.Add(Code("Every file under " + SourceFolder + " must be an .agni file."));
        }

        return problems.Count > 0
            ? new LibraryPackageRead(null, problems)
            : new LibraryPackageRead(new LibraryPackage(id!, version!, target!, dependencies, contract.Contract, sources, certificates), []);
    }

    private static Dictionary<string, byte[]> Entries(ReadOnlyMemory<byte> package)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var stream = new MemoryStream(package.ToArray(), writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > MostEntries)
        {
            throw new InvalidDataException("it holds more than 10,000 files");
        }

        long total = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            if (entry.Length > LargestEntryBytes || (total += entry.Length) > LargestPackageBytes)
            {
                throw new InvalidDataException("the file " + entry.FullName + " is too large");
            }

            using Stream content = entry.Open();
            using var copy = new MemoryStream();
            byte[] chunk = new byte[81920];
            int read;
            while ((read = content.Read(chunk)) > 0)
            {
                if (copy.Length + read > entry.Length)
                {
                    throw new InvalidDataException("the file " + entry.FullName + " is longer than its recorded size");
                }

                copy.Write(chunk, 0, read);
            }

            if (!entries.TryAdd(entry.FullName, copy.ToArray()))
            {
                throw new InvalidDataException("the file " + entry.FullName + " appears twice");
            }
        }

        return entries;
    }

    private static (string? Id, string? Version, string? Target, List<LibraryPackageDependency> Dependencies, string? Problem) ReadNuspec(byte[] bytes)
    {
        var dependencies = new List<LibraryPackageDependency>();
        XDocument document;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 });
            document = XDocument.Load(reader);
        }
        catch (XmlException exception)
        {
            return (null, null, null, dependencies, "The .nuspec file is not valid XML: " + exception.Message);
        }

        XElement? metadata = document.Root?.Element(Nuspec + "metadata");
        string? id = metadata?.Element(Nuspec + "id")?.Value;
        string? version = metadata?.Element(Nuspec + "version")?.Value;
        XElement[] groups = [.. metadata?.Element(Nuspec + "dependencies")?.Elements(Nuspec + "group") ?? []];
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
        {
            return (null, null, null, dependencies, "The .nuspec file names no package id or version.");
        }

        if (id.Contains('/', StringComparison.Ordinal) || id.Contains('\\', StringComparison.Ordinal) || id.Contains("..", StringComparison.Ordinal))
        {
            return (null, null, null, dependencies, "The package id '" + id + "' cannot be a file name.");
        }

        if (groups.Length != 1 || groups[0].Attribute("targetFramework")?.Value is not { Length: > 0 } target
            || target.Contains('/', StringComparison.Ordinal) || target.Contains('\\', StringComparison.Ordinal) || target.Contains("..", StringComparison.Ordinal))
        {
            return (null, null, null, dependencies, "The .nuspec file must have one dependency group with a target framework.");
        }

        foreach (XElement dependency in groups[0].Elements(Nuspec + "dependency"))
        {
            if (dependency.Attribute("id")?.Value is not { Length: > 0 } dependencyId || dependency.Attribute("version")?.Value is not { Length: > 0 } dependencyVersion)
            {
                return (null, null, null, dependencies, "Every dependency in the .nuspec file needs an id and a version.");
            }

            dependencies.Add(new LibraryPackageDependency(dependencyId, dependencyVersion));
        }

        return (id, version, target, dependencies, null);
    }

    private static List<LibraryPackageFile> Texts(Dictionary<string, byte[]> entries, string folder, List<string> problems)
    {
        var files = new List<LibraryPackageFile>();
        foreach ((string name, byte[] bytes) in entries.Where(e => e.Key.StartsWith(folder, StringComparison.Ordinal)).OrderBy(static e => e.Key, StringComparer.Ordinal))
        {
            string shortName = name[folder.Length..];
            if (shortName.Length == 0 || shortName.Contains('/', StringComparison.Ordinal) || shortName.Contains('\\', StringComparison.Ordinal) || shortName is "." or "..")
            {
                problems.Add(Code("The package file " + name + " is not directly inside " + folder + "."));
                continue;
            }

            try
            {
                files.Add(new LibraryPackageFile(shortName, Utf8NoMark.GetString(bytes)));
            }
            catch (DecoderFallbackException)
            {
                problems.Add(Code("The package file " + name + " is not valid UTF-8 text."));
            }
        }

        return files;
    }

    private static string Code(string message) => DiagnosticCodes.LibraryPackageUnreadable.Code + ": " + message;

    private static LibraryPackageRead Refused(string message) => new(null, [Code(message)]);
}
