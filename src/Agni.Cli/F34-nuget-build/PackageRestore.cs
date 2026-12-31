using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Agni.Diagnostics;
using Agni.Emit;

namespace Agni.Cli;

internal sealed record RestoredPackage(
    string Name,
    string Version,
    string Hash,
    string Archive,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> References,
    IReadOnlyList<string> Runtime,
    IReadOnlyList<PackageRuntimeAsset> Assets);

internal sealed record RestoreOutcome(IReadOnlyList<RestoredPackage> Packages, IReadOnlyList<string> Problems)
{
    public IReadOnlyList<string> SecurityWarnings { get; init; } = [];
}

internal static class PackageRestore
{
    public const string RestoreFolder = ".agni/restore";

    public const string RestoreProjectName = "agni-restore.csproj";

    private const string FolderStart = "agni-restore-";

    private const string Placeholder = "_._";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly string[] NotFoundCodes = ["NU1101", "NU1102", "NU1103"];

    private static readonly string[] ConflictCodes = ["NU1605", "NU1107", "NU1106", "NU1608", "NU1109"];

    private static readonly string[] FileGroups = ["compile", "runtime", "native", "resource", "runtimeTargets"];

    private static readonly string[] TargetCodes = ["NU1202", "NU1212", "NU1213"];

    public static string ProjectText(ProjectFile project, string? floatingPackage = null, XElement? sources = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var references = new XElement("ItemGroup");
        foreach (ProjectPackage package in project.Packages)
        {
            string version = string.Equals(package.Name, floatingPackage, StringComparison.OrdinalIgnoreCase) ? "*" : "[" + package.Version + "]";
            references.Add(new XElement("PackageReference", new XAttribute("Include", package.Name), new XAttribute("Version", version)));
        }

        var document = new XElement("Project",
            new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework", project.Target.Moniker),
                new XElement("EnableDefaultItems", "false"),
                new XElement("ManagePackageVersionsCentrally", "false"),
                sources),
            references);
        return document.ToString().ReplaceLineEndings("\n") + "\n";
    }

    public static Task<RestoreOutcome> RestoreAsync(ProjectFile project, string projectFolder, PackageSources sources, string shownProject, string projectText, CancellationToken cancellationToken) =>
        RestoreInAsync(project, Path.Combine(projectFolder, RestoreFolder), sources, shownProject, projectText, null, null, cancellationToken);

    public static string? LinkProblem(string projectFolder) =>
        new[] { ".agni", RestoreFolder, RestoreFolder + "/obj", RestoreFolder + "/" + RestoreProjectName, RestoreFolder + "/obj/project.assets.json", PackageLock.FileName }
            .Where(name => ProjectLinks.IsLink(Path.Combine(projectFolder, name)))
            .Select(static name => $"'{name}' in the project is a link to another place, and Agni writes only inside the project. Remove the link and run the command again.")
            .FirstOrDefault();

    internal static async Task<RestoreOutcome> ReadLocalAsync(ProjectFile project, string projectFolder, string shownProject,
        string projectText, IReadOnlyList<LockedPackage> locked, CancellationToken cancellationToken)
    {
        string folder = Path.Combine(projectFolder, RestoreFolder);
        var lines = new PackageLines(shownProject, projectText) { Target = project.Target.Moniker };
        RestoreOutcome Unavailable() => Failed(lines.Section(DiagnosticCodes.PackageRestoreFailed,
            "This comparison needs locally restored packages matching agni.lock. Run agni check separately before using --diff."));

        if (locked.Count == 0)
        {
            return Unavailable();
        }

        try
        {
            string existing = await File.ReadAllTextAsync(Path.Combine(folder, RestoreProjectName), Utf8NoMark, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(existing, ProjectText(project), StringComparison.Ordinal))
            {
                return Unavailable();
            }

            byte[] assets = await File.ReadAllBytesAsync(Path.Combine(folder, "obj", "project.assets.json"), cancellationToken)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(assets, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (LogProblems(root, lines, null).Count != 0 || !root.GetProperty("targets").TryGetProperty(project.Target.Moniker, out var graph))
            {
                return Unavailable();
            }

            var expected = locked.ToDictionary(p => PackageLock.Key(p.Name, p.Version), StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty item in graph.EnumerateObject())
            {
                if (Text(item.Value, "type") != "package")
                {
                    continue;
                }

                if (!expected.Remove(item.Name, out var package))
                {
                    return Unavailable();
                }

                var library = root.GetProperty("libraries").GetProperty(item.Name);
                if (Text(library, "sha512") != package.Hash || Text(library, "path") != PackageLock.Key(package.Name, package.Version))
                {
                    return Unavailable();
                }
            }

            if (expected.Count != 0)
            {
                return Unavailable();
            }

            var result = await ReadPackagesAsync(root, project.Target.Moniker, lines, cancellationToken).ConfigureAwait(false);
            var names = result.Packages.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return result.Packages.Count == names.Count && result.Packages.All(p => File.Exists(p.Archive))
                && project.Packages.All(p => names.Contains(p.Name)) ? result : Unavailable();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or KeyNotFoundException or FormatException)
        {
            return Unavailable();
        }
    }

    public static async Task<RestoreOutcome> RestoreInAsync(ProjectFile project, string? recordFolder, PackageSources sources, string shownProject, string projectText,
        string? floatingPackage, string? fileText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sources);
        var lines = new PackageLines(shownProject, projectText, fileText) { Target = project.Target.Moniker };
        RemoveOld(Path.GetTempPath(), DateTime.UtcNow.AddDays(-1));
        string folder = FilePaths.PrivateFolder(FolderStart);
        try
        {
            string text = ProjectText(project, floatingPackage);
            string restoreText = ProjectText(project, floatingPackage, sources.Property(folder));
            foreach ((string name, string content) in new[]
            {
                (RestoreProjectName, restoreText),
                ("Directory.Build.props", "<Project />\n"),
                ("Directory.Build.targets", "<Project />\n"),
                ("Directory.Packages.props", "<Project />\n"),
                ("Directory.Build.rsp", string.Empty),
                ("global.json", "{}\n"),
            })
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), content, Utf8NoMark, cancellationToken).ConfigureAwait(false);
            }

            (int exitCode, string output) = await RunRestoreAsync(folder, floatingPackage is not null, cancellationToken).ConfigureAwait(false);
            string assetsPath = Path.Combine(folder, "obj", "project.assets.json");
            if (!File.Exists(assetsPath))
            {
                bool sdkUnavailable = exitCode == -1
                    || output.Contains("No .NET SDKs were found", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("A compatible .NET SDK was not found", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("The application 'restore' does not exist", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("NETSDK1045", StringComparison.Ordinal);
                string message = sdkUnavailable
                    ? "A working .NET SDK is needed for projects with packages. The .NET host reported: "
                    : "The .NET SDK could not download the packages. It said: ";
                return Failed(lines.Section(DiagnosticCodes.PackageRestoreFailed, message + LastLines(output)));
            }

            byte[] assets = await File.ReadAllBytesAsync(assetsPath, cancellationToken).ConfigureAwait(false);
            RestoreOutcome outcome = await ReadAssetsAsync(assets, exitCode, output, project, lines, floatingPackage, cancellationToken).ConfigureAwait(false);
            if (recordFolder is not null && outcome.Problems.Count == 0)
            {
                Directory.CreateDirectory(Path.Combine(recordFolder, "obj"));
                await File.WriteAllTextAsync(Path.Combine(recordFolder, RestoreProjectName), text, Utf8NoMark, cancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(recordFolder, "obj", "project.assets.json"), assets, cancellationToken).ConfigureAwait(false);
            }

            return outcome;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failed(lines.Section(DiagnosticCodes.PackageRestoreFailed,
                $"Agni could not read or write the files of the package restore: {exception.Message}"));
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static void RemoveOld(string parent, DateTime before)
    {
        try
        {
            foreach (DirectoryInfo old in new DirectoryInfo(parent).EnumerateDirectories(FolderStart + "*"))
            {
                RemoveOne(old, before);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void RemoveOne(DirectoryInfo old, DateTime before)
    {
        try
        {
            if (old.LastWriteTimeUtc < before && old.LinkTarget is null)
            {
                old.Delete(recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task<RestoreOutcome> ReadAssetsAsync(byte[] assets, int exitCode, string output, ProjectFile project, PackageLines lines,
        string? floatingPackage, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(assets);
            List<string> problems = LogProblems(document.RootElement, lines, floatingPackage);
            if (problems.Count == 0 && exitCode != 0)
            {
                problems.Add(lines.Section(DiagnosticCodes.PackageRestoreFailed,
                    "The .NET SDK could not download the packages. It said: " + LastLines(output)));
            }

            if (problems.Count > 0)
            {
                return Failed([.. problems]);
            }

            RestoreOutcome restored = await ReadPackagesAsync(document.RootElement, project.Target.Moniker, lines, cancellationToken).ConfigureAwait(false);
            return restored with { SecurityWarnings = KnownSecurityProblems(document.RootElement, restored.Packages) };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return Failed(lines.Section(DiagnosticCodes.PackageRestoreFailed,
                $"Agni could not read what the .NET SDK wrote about the packages: {exception.Message}"));
        }
    }

    public static async Task WriteSecurityWarningsAsync(IReadOnlyList<string> warnings, TextWriter error, CancellationToken cancellationToken)
    {
        foreach (string warning in warnings)
        {
            await error.WriteLineAsync(("Warning: " + warning).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    public static void WriteSecurityWarnings(IReadOnlyList<string> warnings, Utf8JsonWriter writer)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        writer.WriteStartArray("securityWarnings");
        foreach (string warning in warnings)
        {
            writer.WriteStringValue(warning);
        }

        writer.WriteEndArray();
    }

    private static string[] KnownSecurityProblems(JsonElement root, IReadOnlyList<RestoredPackage> packages)
    {
        if (!root.TryGetProperty("logs", out JsonElement logs) || logs.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (JsonElement log in logs.EnumerateArray())
        {
            string? severity = Text(log, "code") switch
            {
                "NU1901" => "low",
                "NU1902" => "moderate",
                "NU1903" => "high",
                "NU1904" => "critical",
                _ => null,
            };
            string? library = Text(log, "libraryId");
            RestoredPackage? package = packages.FirstOrDefault(p => string.Equals(p.Name, library, StringComparison.OrdinalIgnoreCase));
            if (severity is null || package is null)
            {
                continue;
            }

            string last = (Text(log, "message") ?? string.Empty).Split(' ')[^1];
            string more = Uri.TryCreate(last, UriKind.Absolute, out Uri? address) && address.Scheme == Uri.UriSchemeHttps ? ": " + address.AbsoluteUri : string.Empty;
            warnings.Add($"the package {package.Name} {package.Version} has a known security problem ({severity}){more}. If a repaired version exists, 'agni add {package.Name}' brings it.");
        }

        return [.. warnings];
    }

    private static RestoreOutcome Failed(params string[] problems) => new([], problems);

    private static List<string> LogProblems(JsonElement root, PackageLines lines, string? floatingPackage)
    {
        var problems = new List<string>();
        if (!root.TryGetProperty("logs", out JsonElement logs) || logs.ValueKind != JsonValueKind.Array)
        {
            return problems;
        }

        foreach (JsonElement log in logs.EnumerateArray())
        {
            if (!string.Equals(Text(log, "level"), "Error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string code = Text(log, "code") ?? string.Empty;
            string said = OneLine(Text(log, "message") ?? string.Empty);
            string? library = Text(log, "libraryId");
            string sdk = $"The .NET SDK said: {code}: {said}";
            if (NotFoundCodes.Contains(code, StringComparer.Ordinal))
            {
                string version = string.Equals(library, floatingPackage, StringComparison.OrdinalIgnoreCase) ? string.Empty : lines.VersionOf(library);
                problems.Add(lines.Package(DiagnosticCodes.PackageNotFound, library,
                    $"The package '{library}' {version} was not found in the package sources this machine is set up with. {sdk}"));
            }
            else if (ConflictCodes.Contains(code, StringComparer.Ordinal))
            {
                problems.Add(lines.Package(DiagnosticCodes.PackageVersionConflict, library,
                    $"The versions of the package '{library}' conflict: another package needs a different version. {sdk}"));
            }
            else if (TargetCodes.Contains(code, StringComparer.Ordinal))
            {
                problems.Add(lines.Package(DiagnosticCodes.PackageNoLibrary, library,
                    $"The package '{library}' does not support the target {lines.Target}. {sdk}"));
            }
            else
            {
                problems.Add(lines.Package(DiagnosticCodes.PackageRestoreFailed, library, "The .NET SDK could not download the packages. " + sdk));
            }
        }

        return problems;
    }

    private static async Task<RestoreOutcome> ReadPackagesAsync(JsonElement root, string moniker, PackageLines lines, CancellationToken cancellationToken)
    {
        JsonElement targets = root.GetProperty("targets");
        JsonElement? chosen = null;
        foreach (JsonProperty target in targets.EnumerateObject())
        {
            if (string.Equals(target.Name, moniker, StringComparison.OrdinalIgnoreCase))
            {
                chosen = target.Value;
                break;
            }

            if (!target.Name.Contains('/', StringComparison.Ordinal))
            {
                chosen ??= target.Value;
            }
        }

        if (chosen is not { } graph)
        {
            return Failed(lines.Section(DiagnosticCodes.PackageRestoreFailed,
                $"The .NET SDK wrote no packages for the target {moniker}."));
        }

        string[] packageFolders = [.. root.GetProperty("packageFolders").EnumerateObject().Select(static p => p.Name)];
        JsonElement libraries = root.GetProperty("libraries");
        var packages = new List<RestoredPackage>();
        var problems = new List<string>();
        foreach (JsonProperty entry in graph.EnumerateObject())
        {
            if (!string.Equals(Text(entry.Value, "type"), "package", StringComparison.Ordinal))
            {
                continue;
            }

            int slash = entry.Name.IndexOf('/', StringComparison.Ordinal);
            string name = entry.Name[..slash];
            string version = entry.Name[(slash + 1)..];
            JsonElement library = libraries.GetProperty(entry.Name);
            string hash = Text(library, "sha512") ?? string.Empty;
            string relative = Text(library, "path") ?? string.Empty;
            string? packageFolder = packageFolders
                .Select(f => Path.Combine(f, relative))
                .FirstOrDefault(Directory.Exists);
            if (packageFolder is null)
            {
                problems.Add(lines.Package(DiagnosticCodes.PackageRestoreFailed, name,
                    $"The package '{name}' {version} is not in any package folder the .NET SDK named."));
                continue;
            }

            string nupkg = Path.Combine(packageFolder, (name + "." + version).ToLowerInvariant() + ".nupkg");
            if (File.Exists(nupkg))
            {
                string actual = await PackageContentHash.ComputeAsync(nupkg, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, hash, StringComparison.Ordinal))
                {
                    problems.Add(lines.Package(DiagnosticCodes.PackageHashChanged, name,
                        $"The package '{name}' {version} in '{packageFolder}' does not have the content hash the .NET SDK recorded for it, so the downloaded file changed."));
                    continue;
                }
            }

            if (File.Exists(nupkg) && await SwappedFileAsync(entry.Value, nupkg, packageFolder, cancellationToken).ConfigureAwait(false) is { } swapped)
            {
                problems.Add(lines.Package(DiagnosticCodes.PackageHashChanged, name,
                    $"The file '{swapped}' of the package '{name}' {version} in '{packageFolder}' is not the one in the downloaded package. Find out why, then delete that folder and run the command again."));
                continue;
            }

            string[] dependencies = entry.Value.TryGetProperty("dependencies", out JsonElement needed)
                ? [.. needed.EnumerateObject().Select(static d => d.Name)]
                : [];
            packages.Add(new RestoredPackage(name, version, hash, nupkg, dependencies,
                Assets(entry.Value, "compile", packageFolder), Assets(entry.Value, "runtime", packageFolder),
                RuntimeAssets(entry.Value, packageFolder)));
        }

        return problems.Count > 0 ? new RestoreOutcome([], problems) : new RestoreOutcome(packages, []);
    }

    private static async Task<string?> SwappedFileAsync(JsonElement entry, string nupkg, string packageFolder, CancellationToken cancellationToken)
    {
        string[] names = [.. FileGroups
            .Where(group => entry.TryGetProperty(group, out _))
            .SelectMany(group => entry.GetProperty(group).EnumerateObject().Select(static item => item.Name))
            .Where(static item => !string.Equals(Path.GetFileName(item), Placeholder, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)];
        if (names.Length == 0)
        {
            return null;
        }

        await using ZipArchive archive = await ZipFile.OpenReadAsync(nupkg, cancellationToken).ConfigureAwait(false);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry packed in archive.Entries)
        {
            entries.TryAdd(Uri.UnescapeDataString(packed.FullName.Replace('\\', '/')), packed);
        }

        foreach (string name in names)
        {
            if (!SafeRelativePath(name) || !entries.TryGetValue(name, out ZipArchiveEntry? original))
            {
                return name;
            }

            FileStream unpacked;
            try
            {
                unpacked = new FileStream(Path.Combine(packageFolder, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            await using (unpacked)
            {
                await using Stream packed = await original.OpenAsync(cancellationToken).ConfigureAwait(false);
                if (unpacked.Length != original.Length)
                {
                    return name;
                }

                byte[] used = await SHA256.HashDataAsync(unpacked, cancellationToken).ConfigureAwait(false);
                byte[] expected = await SHA256.HashDataAsync(packed, cancellationToken).ConfigureAwait(false);
                if (!used.AsSpan().SequenceEqual(expected))
                {
                    return name;
                }
            }
        }

        return null;
    }

    private static string[] Assets(JsonElement entry, string kind, string packageFolder) =>
        entry.TryGetProperty(kind, out JsonElement items)
            ? [.. items.EnumerateObject()
                .Select(static item => item.Name)
                .Where(static item => item.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetFileName(item), Placeholder, StringComparison.Ordinal))
                .Select(item => Path.GetFullPath(Path.Combine(packageFolder, item.Replace('/', Path.DirectorySeparatorChar))))
                .Order(StringComparer.Ordinal)]
            : [];

    private static PackageRuntimeAsset[] RuntimeAssets(JsonElement entry, string folder)
    {
        var assets = new List<PackageRuntimeAsset>();
        foreach (string group in new[] { "runtime", "native", "resource", "runtimeTargets" })
        {
            if (!entry.TryGetProperty(group, out JsonElement items))
            {
                continue;
            }

            foreach (JsonProperty item in items.EnumerateObject())
            {
                string fileName = Path.GetFileName(item.Name);
                if (fileName == Placeholder)
                {
                    continue;
                }

                string? rid = group == "runtimeTargets" ? Text(item.Value, "rid") : null;
                string? kind = group == "runtimeTargets" ? Text(item.Value, "assetType") : group;
                string? locale = Text(item.Value, "locale");
                if (kind is not ("runtime" or "native" or "resource") || (group == "runtimeTargets" && rid is null))
                {
                    continue;
                }

                string source = Path.GetFullPath(Path.Combine(folder, item.Name));
                string local = rid is not null ? item.Name : locale is not null ? locale + "/" + fileName : fileName;
                if (!SafeRelativePath(item.Name) || !SafeRelativePath(local))
                {
                    throw new FormatException("Restore returned an invalid runtime file path.");
                }

                assets.Add(new PackageRuntimeAsset(source, item.Name, local, kind, rid, locale));
            }
        }

        return [.. assets];
    }

    private static bool SafeRelativePath(string path) =>
        !path.Contains('\\', StringComparison.Ordinal)
        && !path.Contains(':', StringComparison.Ordinal)
        && path.Split('/').All(static segment => segment is not ("" or "." or ".."));

    private static async Task<(int ExitCode, string Output)> RunRestoreAsync(string folder, bool refresh, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(DotnetHost.Executable(DotnetHost.Root()))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            StandardOutputEncoding = Utf8NoMark,
            StandardErrorEncoding = Utf8NoMark,
        };
        foreach (string argument in new[]
        {
            "restore", Path.Combine(folder, RestoreProjectName), "-nologo", "-noAutoResponse", "-nodeReuse:false", "-p:WarningsAsErrors=NU1605%3BNU1608",
            "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false", "-p:ImportDirectoryPackagesProps=false",
            "-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonProps=false", "-p:ImportUserLocationsByWildcardAfterMicrosoftCommonProps=false",
            "-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets=false", "-p:ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false",
            "-p:ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets=false", "-p:ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets=false",
        })
        {
            start.ArgumentList.Add(argument);
        }

        if (refresh)
        {
            start.ArgumentList.Add("--no-http-cache");
        }

        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return (-1, "the .NET SDK could not be started: " + exception.Message);
        }

        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            throw;
        }

        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string OneLine(string text) =>
        string.Join(' ', text.ReplaceLineEndings("\n").Split('\n').Select(static l => l.Trim()).Where(static l => l.Length > 0));

    private static string LastLines(string output)
    {
        string[] errors = [.. output.ReplaceLineEndings("\n").Split('\n').Select(static l => l.Trim()).Where(static l => l.Contains("error", StringComparison.OrdinalIgnoreCase))];
        string[] chosen = errors.Length > 0 ? errors : [.. output.ReplaceLineEndings("\n").Split('\n').Select(static l => l.Trim()).Where(static l => l.Length > 0)];
        string text = string.Join(' ', chosen.TakeLast(3));
        return text.Length == 0 ? "nothing." : text;
    }

    internal sealed class PackageLines(string shownProject, string projectText, string? fileText = null)
    {
        private readonly string[] _lines = projectText.ReplaceLineEndings("\n").Split('\n');

        private readonly string[] _fileLines = (fileText ?? projectText).ReplaceLineEndings("\n").Split('\n');

        public string Target { get; init; } = string.Empty;

        public string Section(DiagnosticCodeInfo code, string message) =>
            Problem(code, SectionLine(), 1, message);

        public string Package(DiagnosticCodeInfo code, string? name, string message)
        {
            (int line, int column) = name is null ? (SectionLine(), 1) : Find(_fileLines, name) ?? (SectionLine(), 1);
            return Problem(code, line, column, message);
        }

        public string VersionOf(string? name)
        {
            if (name is null || Find(_lines, name) is not { } place)
            {
                return string.Empty;
            }

            string line = _lines[place.Line - 1];
            int open = line.IndexOf('"', StringComparison.Ordinal);
            int close = open < 0 ? -1 : line.IndexOf('"', open + 1);
            return close > open ? line[(open + 1)..close] : string.Empty;
        }

        private string Problem(DiagnosticCodeInfo code, int line, int column, string message) =>
            string.Create(CultureInfo.InvariantCulture, $"{code.Code}: {shownProject}:{line}:{column}: {message.Replace("  ", " ", StringComparison.Ordinal)}");

        private int SectionLine()
        {
            for (int i = 0; i < _fileLines.Length; i++)
            {
                if (_fileLines[i].Trim(' ', '\t').StartsWith('['))
                {
                    return i + 1;
                }
            }

            return 1;
        }

        private static (int Line, int Column)? Find(string[] lines, string name)
        {
            bool inPackages = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim(' ', '\t', '\r');
                if (trimmed.StartsWith('['))
                {
                    inPackages = true;
                    continue;
                }

                int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
                if (inPackages && equals > 0 && string.Equals(trimmed[..equals].TrimEnd(' ', '\t'), name, StringComparison.OrdinalIgnoreCase))
                {
                    int column = lines[i].Length - lines[i].TrimStart(' ', '\t').Length + 1;
                    return (i + 1, column);
                }
            }

            return null;
        }
    }
}
