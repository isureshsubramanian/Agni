using Agni.Cache;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Emit;

public sealed class CompileResult
{
    internal CompileResult(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> problems, ProgramFiles? files, string? runtimeLibraryPath)
    {
        Diagnostics = diagnostics;
        Problems = problems;
        Files = files;
        RuntimeLibraryPath = runtimeLibraryPath;
    }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public IReadOnlyList<string> Problems { get; }

    public ProgramFiles? Files { get; }

    public string? RuntimeLibraryPath { get; }

    public bool UsesDatabase { get; init; }

    public IReadOnlyList<string> LibraryFiles { get; init; } = [];

    public bool Succeeded => Files is not null;
}

public sealed record CompileOptions
{
    public string RuntimeLibraryPath { get; init; } = AgniCompiler.DefaultRuntimeLibraryPath;

    public string? NamespaceName { get; init; }

    public PackageLibrarySet? Libraries { get; init; }

    public ICertificateStore? CertificateStore { get; init; }

    public LibraryOutput? Library { get; init; }

    public string? AssemblyName { get; init; }

    public string? LockPath { get; init; }

    public Action? Waiting { get; init; }

    public string? RuntimeFolder { get; init; }

    public bool WritePublishManifest { get; init; }

    public string? NativeRecord { get; init; }
}

public sealed record LibraryOutput(string AssemblyName, IReadOnlyList<EmbeddedResource> Resources);

public static class AgniCompiler
{
    public const string RuntimeLibraryName = "Agni.Runtime.dll";

    public const string NativeRecordName = "Agni.Program.txt";

    public static string DefaultRuntimeLibraryPath => Path.Combine(AppContext.BaseDirectory, RuntimeLibraryName);

    public static Task<CompileResult> CompileAsync(
        string sourceText, string fileName, string outputFolder, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken) =>
        CompileAsync(sourceText, fileName, outputFolder, profile, dotnetRoot, DefaultRuntimeLibraryPath, cancellationToken);

    public static Task<CompileResult> CompileAsync(
        string sourceText,
        string fileName,
        string outputFolder,
        TargetProfile profile,
        string dotnetRoot,
        string runtimeLibraryPath,
        CancellationToken cancellationToken) =>
        CompileAsync(sourceText, fileName, outputFolder, profile, dotnetRoot, runtimeLibraryPath, namespaceName: null, cancellationToken);

    public static Task<CompileResult> CompileAsync(
        string sourceText,
        string fileName,
        string outputFolder,
        TargetProfile profile,
        string dotnetRoot,
        string runtimeLibraryPath,
        string? namespaceName,
        CancellationToken cancellationToken) =>
        CompileAsync(sourceText, fileName, outputFolder, profile,
            new CompileOptions { RuntimeLibraryPath = runtimeLibraryPath, NamespaceName = namespaceName }, dotnetRoot, cancellationToken);

    public static async Task<CompileResult> CompileAsync(
        string sourceText, string fileName, string outputFolder, TargetProfile profile,
        CompileOptions options, string dotnetRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetRoot);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.RuntimeLibraryPath);
        PackageLibrarySet libraries = options.Libraries ?? PackageLibraries.Current;

        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(fileName, sourceText)), cancellationToken).ConfigureAwait(false);
        if (UsesModules(tree))
        {
            CheckedProgram modules = await LoadProgramAsync(tree.File, profile, dotnetRoot, libraries, cancellationToken).ConfigureAwait(false);
            return await CompileAsync(modules, outputFolder, profile, options, dotnetRoot, allowLibrary: true, cancellationToken)
                .ConfigureAwait(false);
        }

        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, profile, dotnetRoot, libraries, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (checkedFile.HasErrors)
        {
            return Refused(diagnostics);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        return await WriteAsync(program, diagnostics, outputFolder, profile, dotnetRoot, allowLibrary: false, options, cancellationToken)
            .ConfigureAwait(false);
    }

    public static bool UsesModules(SyntaxTree tree) =>
        tree.Root.ChildNodes().Any(node => node.Kind == SyntaxKind.RefinesLine || (node.Kind == SyntaxKind.UseLine && !node.ChildNodes().Any()));

    public static Task<CheckedProgram> LoadProgramAsync(SourceFile entry, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken,
        IReadOnlyList<PackageContractModule>? contracts = null, IReadOnlyDictionary<string, string>? sources = null, LibrarySettings? librarySettings = null) =>
        LoadProgramAsync(entry, profile, dotnetRoot, PackageLibraries.Current, cancellationToken, contracts, sources, librarySettings);

    private static async Task<CheckedProgram> LoadProgramAsync(SourceFile entry, TargetProfile profile, string dotnetRoot,
        PackageLibrarySet libraries, CancellationToken cancellationToken, IReadOnlyList<PackageContractModule>? contracts = null,
        IReadOnlyDictionary<string, string>? sources = null, LibrarySettings? librarySettings = null)
    {
        CheckedProgram program = await ProgramLoader.LoadAsync(entry.Path, entry.Text, cancellationToken, contracts: contracts, sources: sources, database: librarySettings).ConfigureAwait(false);
        if (!program.Files.Values.Any(file => ForeignCheck.HasBindings(file.Tree)))
        {
            return program;
        }

        Outcome<string> folder = await ReferencePack.LocateAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!folder.Succeeded)
        {
            return program;
        }

        using ReferenceSet references = await PackageLibraries.OpenReferencesAsync(folder.Value, libraries, cancellationToken).ConfigureAwait(false);
        return await ProgramLoader.LoadAsync(entry.Path, entry.Text, cancellationToken, references, contracts, sources, librarySettings).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<string>> CheckLibraryLinksAsync(
        CheckedProgram program, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken, string? packedLibrary = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.HasErrors || program.Contracts.Count == 0)
        {
            return [];
        }

        IReadOnlyList<string> libraries = PackageLibraries.CatalogLibraries(DefaultRuntimeLibraryPath);
        if (packedLibrary is not null)
        {
            libraries = [.. libraries, packedLibrary];
        }

        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(profile, dotnetRoot, libraries, cancellationToken)
            .ConfigureAwait(false);
        if (!catalog.Succeeded)
        {
            return catalog.Problems;
        }

        using ReferenceCatalog references = catalog.Value;
        var writer = new ProgramWriter(references, profile, "library_check", new Version(1, 0, 0, 0));
        CoreProgram core = await DeepWork.RunAsync(() => CoreLowering.Lower(program), cancellationToken).ConfigureAwait(false);
        return LibraryLinks.Resolve(core, writer).Problems;
    }

    public static Task<CompileResult> CompileAsync(CheckedProgram program, string outputFolder, TargetProfile profile,
        string dotnetRoot, bool allowLibrary, CancellationToken cancellationToken) =>
        CompileAsync(program, outputFolder, profile, dotnetRoot, allowLibrary, namespaceName: null, cancellationToken);

    public static Task<CompileResult> CompileAsync(CheckedProgram program, string outputFolder, TargetProfile profile,
        string dotnetRoot, bool allowLibrary, string? namespaceName, CancellationToken cancellationToken) =>
        CompileAsync(program, outputFolder, profile, new CompileOptions { NamespaceName = namespaceName }, dotnetRoot, allowLibrary, cancellationToken);

    public static Task<CompileResult> CompileLibraryAsync(CheckedProgram program, string outputFolder, TargetProfile profile,
        string dotnetRoot, string? namespaceName, LibraryOutput library, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(library.AssemblyName);
        return CompileAsync(program, outputFolder, profile, new CompileOptions { NamespaceName = namespaceName, Library = library }, dotnetRoot,
            allowLibrary: true, cancellationToken);
    }

    public static async Task<CompileResult> CompileAsync(CheckedProgram program, string outputFolder, TargetProfile profile,
        CompileOptions options, string dotnetRoot, bool allowLibrary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.RuntimeLibraryPath);
        Diagnostic[] diagnostics = [.. program.AllDiagnostics];
        if (program.HasErrors)
        {
            return Refused(diagnostics);
        }

        CoreProgram lowered = await DeepWork.RunAsync(() => CoreLowering.Lower(program), cancellationToken).ConfigureAwait(false);
        return await WriteAsync(lowered, diagnostics, outputFolder, profile, dotnetRoot, allowLibrary, options, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<CompileResult> WriteAsync(CoreProgram program, Diagnostic[] diagnostics, string outputFolder,
        TargetProfile profile, string dotnetRoot, bool allowLibrary, CompileOptions options, CancellationToken cancellationToken)
    {
        string runtimeLibraryPath = options.RuntimeLibraryPath;
        string? namespaceName = options.NamespaceName;
        PackageLibrarySet libraries = options.Libraries ?? PackageLibraries.Current;
        if (namespaceName is not null && !CodeGenerator.IsNamespaceName(namespaceName))
        {
            return Refused(diagnostics, ["'" + namespaceName + "' cannot be a .NET namespace."]);
        }

        IReadOnlyList<string> programProblems = await DeepWork.RunAsync(() => CodeGenerator.CheckProgram(program, allowLibrary), cancellationToken).ConfigureAwait(false);
        if (programProblems.Count != 0)
        {
            return Refused(diagnostics, programProblems);
        }

        if (program.Modules is null)
        {
            CoreProgram lowered = program;
            program = await DeepWork.RunAsync(
                () =>
                {
                    VerificationReport built = Verifier.VerifyForBuild(lowered, options.CertificateStore, cancellationToken);
                    return KeeperVerdicts.MarkProved(lowered, built) with { ProvedSafe = built.ProvedSafe };
                },
                cancellationToken).ConfigureAwait(false);
        }

        if (!File.Exists(runtimeLibraryPath))
        {
            return Refused(diagnostics, ["The Agni run-time library '" + runtimeLibraryPath + "' was not found; compiled programs need it next to them."]);
        }

        bool native = options.NativeRecord is not null;
        IReadOnlyList<string> linked = native ? [.. HandleFiles(program, libraries).Select(static file => Path.Combine(AppContext.BaseDirectory, "libraries", file))] : [];
        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(profile, dotnetRoot, [.. PackageLibraries.CatalogLibraries(runtimeLibraryPath, libraries), .. linked], cancellationToken)
            .ConfigureAwait(false);
        if (!catalog.Succeeded)
        {
            return Refused(diagnostics, catalog.Problems);
        }

        using ReferenceCatalog references = catalog.Value;
        string programName = CodeGenerator.ProgramNameFor(program.Main is { } main ? program.SourceOf(main).Path : program.Source.Path);
        if (options.Library is null && options.AssemblyName is null && CodeGenerator.FileNameProblem(programName) is { } unusable)
        {
            return Refused(diagnostics, [unusable]);
        }

        string assemblyName = options.AssemblyName ?? programName;
        string outputAssembly = options.Library?.AssemblyName ?? assemblyName;
        if (HandleLibrary.IsBundled(outputAssembly) || string.Equals(outputAssembly, HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase))
        {
            return Refused(diagnostics, [$"{outputAssembly} is reserved for the bundled library. Choose a different assembly name."]);
        }

        if (CodeGenerator.LibraryNameClash(assemblyName, references) is { } clash)
        {
            return Refused(diagnostics, [options.AssemblyName is null
                ? clash
                : "A program cannot be named like the .NET library '" + assemblyName + "'. Rename the project file."]);
        }

        LibraryOutput? library = options.Library;
        if (library is not null && CodeGenerator.LibraryNameClash(library.AssemblyName, references) is not null)
        {
            return Refused(diagnostics, ["A library cannot be named like the .NET library '" + library.AssemblyName + "'. Change the name in agni.toml."]);
        }

        Outcome<ProgramWriter> writer = await DeepWork.RunAsync(() => CodeGenerator.Generate(program, references, profile, programName, allowLibrary, namespaceName, library?.AssemblyName ?? assemblyName, native), cancellationToken).ConfigureAwait(false);
        if (!writer.Succeeded)
        {
            return Refused(diagnostics, writer.Problems);
        }

        foreach (EmbeddedResource resource in library?.Resources ?? [])
        {
            writer.Value.AddResource(resource.Name, resource.Content);
        }

        if (options.NativeRecord is { } record)
        {
            writer.Value.AddResource(NativeRecordName, [.. System.Text.Encoding.UTF8.GetBytes(record)]);
        }

        string[] databaseFiles = DatabaseLibraries(program, libraries).Select(static name => name + ".dll").ToArray();
        bool usesDatabase = databaseFiles.Length > 0;
        if (usesDatabase)
        {
            writer.Value.DatabaseDependency = new LibraryIdentity(HandleLibrary.SqlPackage,
                typeof(Agni.Runtime.LibraryHandle).Assembly.GetName().Version!, string.Empty, []);
        }

        writer.Value.OldestVersion = JsonCode.OldestVersion(program);
        writer.Value.InvariantGlobalization = !PackageRuntime.NeedsCultures(libraries.PortableRuntime);
        string publicationFolder = OutputLock.ResolveOutputFolder(outputFolder);
        using IDisposable exclusive = await OutputLock.TakeAsync(
            options.LockPath ?? OutputLock.PathBeside(publicationFolder), options.Waiting, cancellationToken).ConfigureAwait(false);
        if (RuntimeVersionCheck.MixedVersionProblem(options.RuntimeFolder ?? outputFolder, runtimeLibraryPath) is { } mixed)
        {
            return Refused(diagnostics, [mixed]);
        }

        string staging = OutputFiles.Stage(publicationFolder);
        try
        {
            ProgramFiles staged = await OutputFiles.WriteAsync(outputFolder,
                token => writer.Value.SaveAsync(staging, token), cancellationToken).ConfigureAwait(false);
            string runtimeCopy = Path.Combine(outputFolder, RuntimeLibraryName);
            if (!string.Equals(Path.Combine(publicationFolder, RuntimeLibraryName), Path.GetFullPath(runtimeLibraryPath), StringComparison.Ordinal)
                && !string.Equals(Path.GetFullPath(runtimeCopy), Path.GetFullPath(runtimeLibraryPath), StringComparison.Ordinal))
            {
                await OutputFiles.CopyRuntimeAsync(runtimeLibraryPath, Path.Combine(staging, RuntimeLibraryName), cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<string> handleFiles = await CopyHandleLibrariesAsync(program, libraries, staging, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<string> assets = await PackageLibraries.CopyRuntimeAsync(publicationFolder, staging, staged.ProgramPath, profile, libraries, cancellationToken).ConfigureAwait(false);
            string stem = Path.GetFileNameWithoutExtension(staged.ProgramPath);
            string marker = stem + ".agni-database";
            string publishManifest = stem + ".agni-runtime-files";
            if (usesDatabase)
            {
                await OutputFiles.WriteAsync(outputFolder, async token =>
                {
                    await File.WriteAllLinesAsync(Path.Combine(staging, marker), databaseFiles, token).ConfigureAwait(false);
                    return true;
                }, cancellationToken).ConfigureAwait(false);
            }

            List<string> remove = libraries.PortableRuntime.Count == 0 ? [PackageRuntime.ManifestName(staged.ProgramPath)] : [];
            remove.AddRange(await UnusedDatabaseFilesAsync(publicationFolder, marker, databaseFiles, cancellationToken).ConfigureAwait(false));

            if (options.WritePublishManifest && (assets.Count > 0 || handleFiles.Count > 0))
            {
                await OutputFiles.WriteAsync(outputFolder, async token =>
                {
                    await File.WriteAllLinesAsync(Path.Combine(staging, publishManifest), assets.Concat(handleFiles), token).ConfigureAwait(false);
                    return true;
                }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                remove.Add(publishManifest);
            }

            OutputFiles.Commit(staging, publicationFolder, remove);
            var files = new ProgramFiles(
                Path.Combine(outputFolder, Path.GetFileName(staged.ProgramPath)),
                Path.Combine(outputFolder, Path.GetFileName(staged.PdbPath)),
                Path.Combine(outputFolder, Path.GetFileName(staged.RuntimeConfigPath)));
            return new CompileResult(diagnostics, [], files, runtimeCopy) { UsesDatabase = usesDatabase, LibraryFiles = handleFiles };
        }
        catch (Exception exception) when (exception is RuntimeAssetReadException or PackageRuntimeConflictException)
        {
            return Refused(diagnostics, [exception.Message]);
        }
        finally
        {
            OutputFiles.Remove(staging);
        }
    }

    public static async Task<IReadOnlyList<string>> UnusedDatabaseFilesAsync(
        string folder, string marker, string[] current, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, marker);
        if (!File.Exists(path))
        {
            return [];
        }

        HashSet<string> keep = new(current, StringComparer.Ordinal);
        foreach (string other in Directory.EnumerateFiles(folder, "*.agni-database"))
        {
            if (!string.Equals(Path.GetFileName(other), marker, StringComparison.Ordinal))
            {
                keep.UnionWith(await RecordedDatabaseFilesAsync(other, cancellationToken).ConfigureAwait(false));
            }
        }

        IEnumerable<string> recorded = await RecordedDatabaseFilesAsync(path, cancellationToken).ConfigureAwait(false);
        List<string> remove = [.. recorded.Where(file => !keep.Contains(file))];
        if (current.Length == 0)
        {
            remove.Add(marker);
        }

        return remove;
    }

    private static async Task<IEnumerable<string>> RecordedDatabaseFilesAsync(string path, CancellationToken cancellationToken)
    {
        string[] recorded = await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false);
        return recorded.Length == 0
            ? ["Agni.Database.dll"]
            : recorded.Where(static name => HandleLibrary.DatabaseLibraries.Contains(Path.GetFileNameWithoutExtension(name), StringComparer.Ordinal)).Distinct(StringComparer.Ordinal);
    }

    internal static async Task<IReadOnlyList<string>> CopyHandleLibrariesAsync(CoreProgram program, PackageLibrarySet libraries, string folder, CancellationToken cancellationToken)
    {
        string[] files = HandleFiles(program, libraries);
        foreach (string file in files)
        {
            await OutputFiles.CopyRuntimeAsync(Path.Combine(AppContext.BaseDirectory, "libraries", file),
                Path.Combine(folder, file), cancellationToken).ConfigureAwait(false);
        }

        return files;
    }

    private static string[] HandleFiles(CoreProgram program, PackageLibrarySet libraries) =>
        [.. program.HandleLibraries
            .Where(static name => name != HandleLibrary.DatabasePackage)
            .Union(DatabaseLibraries(program, libraries), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(static name => name + ".dll")];

    private static string[] DatabaseLibraries(CoreProgram program, PackageLibrarySet libraries)
    {
        HashSet<string> used = new(program.HandleLibraries.Where(static name => HandleLibrary.DatabaseLibraries.Contains(name, StringComparer.Ordinal)), StringComparer.Ordinal);
        bool legacy = program.HandleLibraries.Contains(HandleLibrary.DatabasePackage, StringComparer.Ordinal);
        if (used.Count == 0 && !legacy && !libraries.UsesDatabase)
        {
            return [];
        }

        used.Add(HandleLibrary.SqlPackage);
        if ((legacy || libraries.UsesDatabase) && program.Database?.Values.GetValueOrDefault("kind") is { } kind)
        {
            used.Add(DatabaseProvider(kind));
        }

        return [.. used.Order(StringComparer.Ordinal)];
    }

    internal static string DatabaseProvider(string kind) => kind switch
    {
        "sqlite" => "Agni.Sqlite",
        "postgresql" => "Agni.Postgres",
        "sqlserver" => "Agni.SqlServer",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static CompileResult Refused(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? problems = null) =>
        new(diagnostics, problems ?? [], files: null, runtimeLibraryPath: null);

}
