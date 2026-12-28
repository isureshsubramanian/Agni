using System.Buffers;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Agni.Diagnostics;
using Agni.Emit;

namespace Agni.Cli;

internal sealed record NativeOutcome(CompileResult Compiled, NativeOutputFiles? Files, IReadOnlyList<string> Problems, IReadOnlyList<string> Notes);

internal static class NativeBuild
{
    public const string FolderStart = "agni-build-";

    private static readonly (string Library, string Package)[] Drivers =
        [("Agni.Sqlite.dll", "Microsoft.Data.Sqlite"), ("Agni.Postgres.dll", "Npgsql"), ("Agni.SqlServer.dll", "Microsoft.Data.SqlClient")];

    private static readonly SearchValues<char> UnsafeInFolder = SearchValues.Create(" \t\r\n;,'\"$()&*\\<>|:?%`");

    private static readonly string[] SymbolEndings = [".pdb", ".dbg", ".a", ".lib", ".xml"];

    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };

    private static readonly string[] NetworkCodes = ["NU1301", "NU1101", "NU1102", "NU1103", "NU1100"];

    public static async Task<NativeOutcome> RunAsync(string shownSource, string outputFolder, ProjectPackages? packages,
        Func<string, string, Task<CompileResult>> compile, TextWriter progress, Action waiting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compile);
        if (OperatingSystem.IsWindows())
        {
            RemoveOldEmpty(Path.GetTempPath(), DateTime.UtcNow.AddHours(-1));
        }

        string folder = FilePaths.PrivateFolder(FolderStart);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void End(PosixSignalContext context)
        {
            context.Cancel = true;
            ending.Cancel();
        }

        using PosixSignalRegistration? onTerminate = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, End);
        using PosixSignalRegistration? onHangUp = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, End);
        try
        {
            return await BuildAsync(folder, shownSource, outputFolder, packages, compile, progress, waiting, ending.Token).ConfigureAwait(false);
        }
        finally
        {
            await RemoveAsync(folder).ConfigureAwait(false);
        }
    }

    private static async Task<NativeOutcome> BuildAsync(string folder, string shownSource, string outputFolder, ProjectPackages? packages,
        Func<string, string, Task<CompileResult>> compile, TextWriter progress, Action waiting, CancellationToken cancellationToken)
    {
        string root = SdkRoot();
        string system = NativeTools.ThisSystem;
        (NativeVersion? version, string? problem) = NativeVersion.Read(root, ProjectTarget.Current.Moniker, system);
        string input = Path.Combine(folder, NativeProject.InputFolder);
        CompileResult result = await compile(input, Record(version?.Runtime ?? "unknown")).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new NativeOutcome(result, null, [], []);
        }

        if (version is null)
        {
            return Refused(result, problem!);
        }

        if (DriverProblem(result, packages) is { } driver)
        {
            return Refused(result, driver);
        }

        string program = Path.GetFileNameWithoutExtension(result.Files!.ProgramPath);
        if ((NameProblem(program) ?? FolderProblem(folder) ?? SpaceProblem(FreeSpace(folder))) is { } unsuitable)
        {
            return Refused(result, unsuitable);
        }

        await NativeOutput.PrepareAsync(program, outputFolder, waiting, cancellationToken).ConfigureAwait(false);
        string home = Directory.CreateDirectory(Path.Combine(folder, "home")).FullName;
        string temporary = Directory.CreateDirectory(Path.Combine(folder, "tmp")).FullName;
        Dictionary<string, string> environment = NativeTools.CleanEnvironment(home, temporary);
        if (await NativeTools.MissingAsync(folder, environment, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Refused(result, missing);
        }

        var linked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string library in result.LibraryFiles.Append(AgniCompiler.RuntimeLibraryName))
        {
            linked[library] = Path.Combine(input, library);
        }

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string library, string package) in LinkedPackages(packages))
        {
            string name = Path.GetFileName(library);
            if (!linked.TryAdd(name, library))
            {
                return Refused(result, $"The package {package} brings a library named {name}, and Agni has one with the same name.");
            }

            if (IsFromOlderAgni(library))
            {
                return Refused(result, $"The package {package} was made with an Agni version before 2.0.0, and such a package cannot go into a built program. Use a newer version of it. If it is your own, raise its version number, pack it again with this version of Agni and use the new number; agni run still runs the program.");
            }

            File.Copy(library, Path.Combine(input, name), overwrite: true);
            owners[Path.GetFileNameWithoutExtension(name)] = package;
        }

        PackageRuntimeAsset[] beside = Beside(packages);
        var settings = new NativeSettings(program, ProjectTarget.Current.Moniker, system,
            packages?.Libraries.NeedsCultures ?? false, [.. linked.Keys.Order(StringComparer.Ordinal)]);
        await NativeProject.WriteAsync(folder, settings, version.Sdk, cancellationToken).ConfigureAwait(false);
        if (!version.IsDownloaded(NativeTools.PackageFolder, system))
        {
            await progress.WriteLineAsync("The first build downloads about 45 MB of Microsoft's own files from nuget.org. Later builds do not need the network.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        (int exit, string output) = await NativeTools.RunAsync(Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"),
            ["publish", NativeProject.FileName, "-c", "Release", "-o", NativeProject.OutputFolder, "-nologo", "-noAutoResponse", "-nodeReuse:false", "-m:1", "-tl:off", "-v:minimal", "-clp:NoSummary;ForceNoAlign"],
            folder, environment, cancellationToken).ConfigureAwait(false);
        string[] managed = [.. linked.Keys.Append(program + ".dll").Select(name => Path.Combine(input, name))];
        IReadOnlyList<NativeWarning> warnings = NativeWarnings.Read(output, managed);
        IReadOnlyList<string> problems = NativeWarnings.Problems(warnings, program, shownSource, owners);
        if (problems.Count > 0)
        {
            return Refused(result, [.. problems]);
        }

        string built = Path.Combine(folder, NativeProject.OutputFolder, NativeOutput.FileName(program));
        if (exit != 0 || !File.Exists(built))
        {
            return Refused(result, Failure(output, folder));
        }

        string compilerInput = Path.Combine(folder, "obj", "Release", settings.Moniker, system, "native", program + ".ilc.rsp");
        string[] used = File.Exists(compilerInput) ? await File.ReadAllLinesAsync(compilerInput, cancellationToken).ConfigureAwait(false) : [];
        if (version.UsedProblem(used) is { } different)
        {
            return Refused(result, different);
        }

        NativeOutputFiles files = await NativeOutput.PublishAsync(program, built, [.. beside.Select(static asset => asset.Source)],
            [.. (packages?.Reached ?? []).SelectMany(static p => p.Assets).Select(static asset => new NativeInput(asset.LocalPath, asset.Source))],
            outputFolder, waiting, cancellationToken).ConfigureAwait(false);
        return new NativeOutcome(result, files, [], [.. NativeWarnings.Others(output).Select(line => Private(line, folder))]);
        }

    public static string Record(string runtime) =>
        NativeOutput.RecordStart + "\nAgni " + LibraryBuild.RuntimeVersion() + "\n.NET " + runtime + "\nSystem " + NativeTools.ThisSystem + "\n";

    private static NativeOutcome Refused(CompileResult result, params string[] problems) => new(result, null, problems, []);

    private static string SdkRoot()
    {
        string? running = Path.GetDirectoryName(typeof(object).Assembly.Location);
        for (int i = 0; i < 3 && running is not null; i++)
        {
            running = Path.GetDirectoryName(running);
        }

        return running is not null && Directory.Exists(Path.Combine(running, "sdk")) ? running : DotnetHost.Root() ?? running ?? ".";
    }

    private static string? DriverProblem(CompileResult result, ProjectPackages? packages)
    {
        foreach ((string library, string package) in Drivers)
        {
            if (result.LibraryFiles.Contains(library, StringComparer.Ordinal)
                && packages?.Reached.Any(found => found.Name.Equals(package, StringComparison.OrdinalIgnoreCase)) != true)
            {
                return $"This program opens a database, and the database driver {package} is not in agni.toml, so it cannot be put into the program. Run agni add {package} and build again.";
            }
        }

        return null;
    }

    internal static bool IsFromOlderAgni(string library)
    {
        using FileStream stream = File.OpenRead(library);
        using var image = new PEReader(stream);
        if (!image.HasMetadata)
        {
            return false;
        }

        MetadataReader reader = image.GetMetadataReader();
        bool Refers(string name) => reader.TypeReferences.Select(reader.GetTypeReference)
            .Any(type => reader.StringComparer.Equals(type.Name, name) && reader.StringComparer.Equals(type.Namespace, "Agni.Runtime"));
        return Refers("IAgniData") && !Refers("IAgniDataMetadata`1");
    }

    private static IEnumerable<(string Library, string Package)> LinkedPackages(ProjectPackages? packages)
    {
        if (packages is null)
        {
            yield break;
        }

        Dictionary<string, string> here = packages.ForThisSystem
            .Where(static asset => asset.Kind == "runtime" && asset.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .GroupBy(static asset => Path.GetFileName(asset.Source), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First().Source, StringComparer.OrdinalIgnoreCase);
        foreach (string library in packages.Libraries.Runtime)
        {
            string chosen = here.GetValueOrDefault(Path.GetFileName(library)) ?? library;
            string owner = packages.Reached.FirstOrDefault(package => package.Runtime.Contains(library, StringComparer.Ordinal))?.Name ?? Path.GetFileNameWithoutExtension(library);
            yield return (chosen, owner);
        }
    }

    private static PackageRuntimeAsset[] Beside(ProjectPackages? packages) =>
        packages is null ? []
        : [.. packages.ForThisSystem.Concat(packages.Reached.SelectMany(static package => package.Assets).Where(static asset => asset.Rid is null))
            .Where(static asset => asset.Kind == "native" && !SymbolEndings.Contains(Path.GetExtension(asset.Source), StringComparer.OrdinalIgnoreCase))
            .DistinctBy(static asset => Path.GetFileName(asset.Source), StringComparer.OrdinalIgnoreCase)];

    private static string Failure(string output, string folder)
    {
        string[] errors = [.. output.ReplaceLineEndings("\n").Split('\n').Select(static line => line.Trim())
            .Where(static line => line.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal)];
        if (errors.Any(static line => NetworkCodes.Any(code => line.Contains(code, StringComparison.Ordinal))))
        {
            return "The first build needs about 45 MB of Microsoft's own files from nuget.org, and they could not be downloaded. Check the network connection and run agni build again; later builds do not need it.";
        }

        string[] said = errors.Length > 0 ? errors : [.. output.ReplaceLineEndings("\n").Split('\n').Where(static line => line.Trim().Length > 0)];
        return "The program could not be made. The tools said: " + Private(string.Join(' ', said.TakeLast(3)), folder);
    }

    private static string Private(string text, string folder) =>
        text.Replace("/private" + folder, ".", StringComparison.Ordinal).Replace(folder, ".", StringComparison.Ordinal);

    internal const long LeastSpace = 64_000_000;

    internal static string? NameProblem(string program) => program.IndexOfAny([',', ';', '$']) is >= 0 and int at
        ? $"The tools that make a program cannot take a file name with '{program[at]}'. Give the .agni file another name; agni run still runs it."
        : null;

    internal static string? FolderProblem(string folder)
    {
        int at = OperatingSystem.IsWindows() ? -1 : folder.AsSpan().IndexOfAny(UnsafeInFolder);
        return at < 0 ? null
            : $"The tools that make a program cannot work in the folder for temporary files, because its path has {(char.IsWhiteSpace(folder[at]) ? "a space" : $"'{folder[at]}'")} in it: {folder}. Set TMPDIR to a folder without it and build again.";
    }

    internal static string? SpaceProblem(long free) => free >= LeastSpace ? null
        : $"There is too little free space in the folder for temporary files ({free / 1_000_000} MB), and making a program needs about {LeastSpace / 1_000_000} MB. Free some space, or set {FilePaths.TemporaryVariable} to a folder on another disk.";

    private static long FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue;
        }
    }

    internal static void RemoveOldEmpty(string temporary, DateTime before)
    {
        try
        {
            foreach (DirectoryInfo old in new DirectoryInfo(temporary).EnumerateDirectories(FolderStart + "*"))
            {
                if (old.CreationTimeUtc < before && old.LinkTarget is null
                    && old.EnumerateFileSystemInfos("*", Everything).All(static entry => entry is DirectoryInfo && (entry.Attributes & FileAttributes.ReparsePoint) == 0))
                {
                    old.Delete(recursive: true);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    private static async Task RemoveAsync(string folder)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
        }
    }
}
