using System.Buffers.Binary;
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
    IReadOnlyList<LibraryPackageFile> Certificates)
{
    public string? Authors { get; init; }

    public string? Description { get; init; }

    public string? License { get; init; }

    public string? Repository { get; init; }
}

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
    public ReadOnlyMemory<byte> StoredContract { get; init; }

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

        if (entries.Count > MostEntries)
        {
            throw new InvalidDataException("The package holds more than 10,000 files.");
        }

        long total = 0;
        foreach ((string name, byte[] bytes) in entries)
        {
            CheckEntrySize(name, bytes.LongLength, ref total);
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

        if (buffer.Length > LargestPackageBytes)
        {
            throw new InvalidDataException("The package is larger than 256 MiB.");
        }

        byte[] package = buffer.ToArray();
        MarkReadableFiles(package);
        return package;
    }

    private static void MarkReadableFiles(byte[] package)
    {
        const uint EndSignature = 0x06054b50;
        const uint EntrySignature = 0x02014b50;
        const byte UnixMadeBy = 3;
        const uint ReadableFile = 0x81A4u << 16;
        int end = -1;
        for (int at = package.Length - 22; at >= 0; at--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(at)) == EndSignature)
            {
                end = at;
                break;
            }
        }

        if (end < 0)
        {
            throw new InvalidOperationException("The package has no zip directory.");
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(end + 10));
        int offset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(end + 16)));
        for (int index = 0; index < count; index++)
        {
            if (offset + 46 > package.Length || BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(offset)) != EntrySignature)
            {
                throw new InvalidOperationException("The package's zip directory is not readable.");
            }

            package[offset + 5] = UnixMadeBy;
            BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(offset + 38, 4), ReadableFile);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + 28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + 30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + 32));
            offset += 46 + nameLength + extraLength + commentLength;
        }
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

        var metadata = new XElement(Nuspec + "metadata",
            new XElement(Nuspec + "id", content.Id),
            new XElement(Nuspec + "version", content.Version));
        if (content.Authors is { } authors)
        {
            metadata.Add(new XElement(Nuspec + "authors", authors));
        }

        if (content.Description is { } description)
        {
            metadata.Add(new XElement(Nuspec + "description", description));
        }

        if (content.License is { } license)
        {
            metadata.Add(new XElement(Nuspec + "license", new XAttribute("type", "expression"), license));
        }

        if (content.Repository is { } repository)
        {
            metadata.Add(new XElement(Nuspec + "repository", new XAttribute("url", repository)));
        }

        metadata.Add(new XElement(Nuspec + "dependencies", group));
        var document = new XDocument(new XElement(Nuspec + "package", metadata));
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
                return Refused("The package '" + path + "' is larger than 256 MiB.");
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
        if (package.Length > LargestPackageBytes)
        {
            return Refused("The package is larger than 256 MiB.");
        }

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
            : new LibraryPackageRead(new LibraryPackage(id!, version!, target!, dependencies, contract.Contract, sources, certificates), []) { StoredContract = contract.StoredContract };
    }

    public static byte[]? LibraryBytes(ReadOnlyMemory<byte> package, string id, string target)
    {
        try
        {
            return Entries(package).GetValueOrDefault(LibraryPath(id, target));
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static void CheckEntrySize(string name, long length, ref long total)
    {
        total += length;
        if (length > LargestEntryBytes || total > LargestPackageBytes)
        {
            throw new InvalidDataException("the file " + name + " is too large");
        }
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

            CheckEntrySize(entry.FullName, entry.Length, ref total);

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
