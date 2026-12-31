using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Metadata.MayUse;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed class PackageProblemsException(IReadOnlyList<string> problems) : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

internal sealed record PackagePreparation(IReadOnlyList<string> Problems, IReadOnlyList<string> WithoutLibrary);

internal sealed class ProjectPackages
{
    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private readonly System.Threading.Lock _gate = new();

    private Task<PackagePreparation>? _prepared;

    private HashSet<string> _framework = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, IReadOnlyList<(Powers Power, string Part)>> _powers = new(StringComparer.OrdinalIgnoreCase);

    public ProjectPackages(ProjectFile project, string fullPath, string shownPath, string text, PackageLibrarySet libraries)
    {
        Project = project;
        FullPath = fullPath;
        ShownPath = shownPath;
        Text = text;
        Libraries = libraries;
    }

    public ProjectFile Project { get; }

    public string FullPath { get; }

    public string ShownPath { get; }

    public string Text { get; }

    public PackageLibrarySet Libraries { get; }

    public IReadOnlyList<string> SecurityWarnings { get; private set; } = [];

    public IReadOnlyList<RestoredPackage> Reached { get; private set; } = [];

    public IReadOnlyList<UsedLibrary> Contracts { get; private set; } = [];

    public IReadOnlyList<PackageRuntimeAsset> ForThisSystem { get; private set; } = [];

    public static IReadOnlyList<Diagnostic> CheckUses(IReadOnlyList<PackageUse> uses, ProjectFile? project)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var diagnostics = new List<Diagnostic>();
        foreach (PackageUse use in uses)
        {
            if (use.Name is null)
            {
                diagnostics.Add(Error(DiagnosticCodes.PackageNotListed, use,
                    "A use package line names one package in plain double quotes, as in use package \"Humanizer\"; package names use English letters, digits, dots, dashes and underscores."));
            }
            else if (project is null)
            {
                diagnostics.Add(Error(DiagnosticCodes.PackageUseWithoutProject, use,
                    $"The package '{use.Name}' is used, but there is no agni.toml beside this file or in a folder above it to list it with an exact version."));
            }
            else if (!project.Packages.Any(p => string.Equals(p.Name, use.Name, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Add(Error(DiagnosticCodes.PackageNotListed, use,
                    $"The package '{use.Name}' is not listed under [packages] in agni.toml. Add a line such as {use.Name} = \"1.0.0\" with the exact version to use."));
            }
        }

        return diagnostics;
    }

    public static IReadOnlyList<Diagnostic> WithoutLibrary(IReadOnlyList<PackageUse> uses, IReadOnlyList<string> names, string target)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(names);
        return [.. uses
            .Where(use => use.Name is not null && names.Contains(use.Name, StringComparer.OrdinalIgnoreCase))
            .Select(use => Error(DiagnosticCodes.PackageNoLibrary, use,
                $"The package '{use.Name}' has no .NET library for the target {target}, so nothing in it can be called."))];
    }

    public Task<PackagePreparation> PrepareAsync(IReadOnlyList<string> used, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(used);
        lock (_gate)
        {
            _prepared ??= RestoreAsync(used, false, cancellationToken);
            return _prepared;
        }
    }

    public Task<PackagePreparation> PreparePreviewAsync(IReadOnlyList<string> used, CancellationToken cancellationToken) =>
        RestoreAsync(used, true, cancellationToken);

    private async Task<PackagePreparation> RestoreAsync(IReadOnlyList<string> used, bool preview, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(FullPath) ?? ".";
        string lockPath = Path.Combine(folder, PackageLock.FileName);
        string shownLock = ShownPaths.Slashes(Path.Join(Path.GetDirectoryName(ShownPath) ?? string.Empty, PackageLock.FileName));
        PackageSources sources = preview ? new PackageSources(null, null, null) : PackageSources.For(folder);
        if (!preview && (PackageRestore.LinkProblem(folder) ?? sources.Problem) is { } unsafeProblem)
        {
            return Refused(PackageLock.Problem(DiagnosticCodes.PackageRestoreFailed, ShownPath, 1, unsafeProblem));
        }

        string? lockText = null;
        try
        {
            if (File.Exists(lockPath))
            {
                lockText = await File.ReadAllTextAsync(lockPath, Utf8NoMark, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return Refused(PackageLock.Problem(DiagnosticCodes.PackageLockNotUnderstood, shownLock, 1, $"agni.lock could not be read: {exception.Message}"));
        }

        PackageLockReading locked = PackageLock.Read(shownLock, lockText ?? string.Empty);
        if (locked.Problems.Count > 0)
        {
            return new PackagePreparation(locked.Problems, []);
        }

        if (Project.Packages.Where(p => !locked.Packages.Any(l => string.Equals(l.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(p => sources.Unlocked(p.Name)).FirstOrDefault() is { } unknown)
        {
            return Refused(PackageLock.Problem(DiagnosticCodes.PackageRestoreFailed, ShownPath, 1, unknown));
        }

        RestoreOutcome restored = preview
            ? await PackageRestore.ReadLocalAsync(Project, folder, ShownPath, Text, locked.Packages, cancellationToken).ConfigureAwait(false)
            : await PackageRestore.RestoreAsync(Project, folder, sources, ShownPath, Text, cancellationToken).ConfigureAwait(false);
        if (restored.Problems.Count > 0)
        {
            return new PackagePreparation(restored.Problems, []);
        }

        SecurityWarnings = restored.SecurityWarnings;
        IReadOnlyList<string> changed = PackageLock.CheckHashes(shownLock, locked.Packages, restored.Packages);
        if (changed.Count > 0)
        {
            return new PackagePreparation(changed, []);
        }

        if (preview)
        {
            return await ChooseLibrariesAsync(restored.Packages, used, cancellationToken).ConfigureAwait(false);
        }

        if (restored.Packages.Where(p => !locked.Packages.Any(l => string.Equals(PackageLock.Key(l.Name, l.Version), PackageLock.Key(p.Name, p.Version), StringComparison.OrdinalIgnoreCase)))
            .Select(p => sources.Unlocked(p.Name)).FirstOrDefault() is { } unlocked)
        {
            return Refused(PackageLock.Problem(DiagnosticCodes.PackageRestoreFailed, ShownPath, 1, unlocked));
        }

        IReadOnlyList<string> differences = PackageLock.Changes(locked.Packages, restored.Packages, includeUnused: false);
        if (differences.Count > 0)
        {
            return Refused(PackageLock.Problem(DiagnosticCodes.PackageNotLocked, shownLock, 1,
                $"The packages differ from agni.lock: {string.Join("; ", differences)}. If a person wants this change, run agni add without a name and keep the new agni.lock with the project."));
        }

        return await ChooseLibrariesAsync(restored.Packages, used, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PackagePreparation> ChooseLibrariesAsync(IReadOnlyList<RestoredPackage> packages, IReadOnlyList<string> used, CancellationToken cancellationToken)
    {
        var byName = packages.ToDictionary(static p => p.Name, StringComparer.OrdinalIgnoreCase);
        var reached = new List<RestoredPackage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var waiting = new Queue<string>(used);
        while (waiting.Count > 0)
        {
            string name = waiting.Dequeue();
            if (!seen.Add(name) || !byName.TryGetValue(name, out RestoredPackage? package))
            {
                continue;
            }

            reached.Add(package);
            foreach (string dependency in package.Dependencies)
            {
                waiting.Enqueue(dependency);
            }
        }

        string matchingVersion = LibraryBuild.RuntimeVersion();
        var databasePackages = new List<string>();
        foreach (RestoredPackage package in reached)
        {
            if (package.Name.Equals(HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase))
            {
                return Refused(PackageLock.Problem(DiagnosticCodes.PackageVersionConflict, ShownPath, 1,
                    $"The dependency '{package.Name}' uses the former database runtime. Repack the library with this version of Agni."));
            }

            if (HandleLibrary.DatabaseLibraries.FirstOrDefault(name => name.Equals(package.Name, StringComparison.OrdinalIgnoreCase)) is not { } bundled)
            {
                continue;
            }

            if (!package.Version.Equals(matchingVersion, StringComparison.OrdinalIgnoreCase))
            {
                return Refused(PackageLock.Problem(DiagnosticCodes.PackageVersionConflict, ShownPath, 1,
                    $"A dependency needs a different version of {bundled}. Use the matching version of Agni."));
            }

            databasePackages.Add(bundled);
        }

        RestoredPackage[] external = [.. reached.Where(static package => !HandleLibrary.IsBundled(package.Name))];
        string[] withoutLibrary = [.. used.Where(name => byName.TryGetValue(name, out RestoredPackage? p) && p.References.Count == 0 && p.Dependencies.Count == 0)];
        HashSet<string> framework = await FrameworkLibrariesAsync(cancellationToken).ConfigureAwait(false);
        _framework = framework;
        var references = new Dictionary<string, (string Path, string Package)>(StringComparer.OrdinalIgnoreCase);
        var runtime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (RestoredPackage package in external.OrderBy(static p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (string library in package.References)
            {
                string name = Path.GetFileNameWithoutExtension(library);
                if (framework.Contains(name) || IsBundledAsset(library))
                {
                    continue;
                }

                if (references.TryGetValue(name, out (string Path, string Package) earlier))
                {
                    problems.Add(PackageLock.Problem(DiagnosticCodes.PackageVersionConflict, ShownPath, 1,
                        $"The packages '{earlier.Package}' and '{package.Name}' both bring a library named {name}; Agni cannot tell which one a binding means."));
                    continue;
                }

                references[name] = (library, package.Name);
            }

            foreach (string library in package.Runtime)
            {
                string name = Path.GetFileNameWithoutExtension(library);
                if (!framework.Contains(name) && !IsBundledAsset(library))
                {
                    runtime.TryAdd(name, library);
                }
            }
        }

        if (problems.Count > 0)
        {
            return new PackagePreparation(problems, []);
        }

        (IReadOnlyList<UsedLibrary> contracts, IReadOnlyList<string> contractProblems) = LibraryImports.Read(
            external.Where(p => UsedForContracts(p, used, byName)), ShownPath, external);
        if (contractProblems.Count > 0)
        {
            return new PackagePreparation(contractProblems, []);
        }

        foreach (UsedLibrary contract in contracts)
        {
            if (IsBundledAsset(contract.RuntimePath))
            {
                return Refused(PackageLock.Problem(DiagnosticCodes.PackageVersionConflict, ShownPath, 1,
                    $"The package '{contract.Module.Package}' uses a reserved Agni library filename."));
            }

            string name = Path.GetFileNameWithoutExtension(contract.RuntimePath);
            if (references.ContainsKey(name))
            {
                references[name] = (contract.RuntimePath, contract.Module.Package);
            }
        }

        Contracts = contracts;
        Reached = reached;
        string[] runtimePaths = [.. runtime.Values.Order(StringComparer.Ordinal)];
        Libraries.Use([.. references.Values.Select(static r => r.Path).Order(StringComparer.Ordinal)], runtimePaths, databasePackages);
        IEnumerable<PackageRuntimeAsset> externalAssets = external.SelectMany(static p => p.Assets).Where(static a => !IsBundledAsset(a.LocalPath));
        if (externalAssets.Any(static a => a.Rid is not null || a.Kind == "native"
            || (a.Kind == "runtime" && !a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))
        {
            var copiedRuntime = runtimePaths.ToHashSet(StringComparer.Ordinal);
            Libraries.UsePortableRuntime([.. external.Select(p => new PackageRuntimeGroup(p.Name, p.Version,
                [.. p.Assets.Where(a => !IsBundledAsset(a.LocalPath)
                    && (a.Rid is not null || a.Kind != "runtime"
                        || !a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || copiedRuntime.Contains(a.Source)))]))]);
        }

        PackageRuntimeAsset[] here = [.. externalAssets.Where(static a => a.Rid is not null && RidOrder(a.Rid) >= 0)
            .OrderBy(static a => RidOrder(a.Rid!))];
        ForThisSystem = here;
        ForeignLibraries.Register(
            [.. here.Where(static a => a.Kind == "runtime" && a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(static a => a.Source), .. runtimePaths],
            here.Where(static a => a.Kind == "native").Select(static a => a.Source));
        return new PackagePreparation([], withoutLibrary);
    }

    public HashSet<string> LibraryNames() =>
        new(Reached.SelectMany(LibrariesOf).Select(static path => Path.GetFileNameWithoutExtension(path)).Append("Agni.Runtime"), StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<(Powers Power, string Part)>> PowersOfAsync(RestoredPackage package, IReadOnlySet<string> packageLibraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (_powers.TryGetValue(package.Name, out IReadOnlyList<(Powers Power, string Part)>? known))
        {
            return known;
        }

        var found = new List<(Powers Power, string Part)>();
        foreach (string library in LibrariesOf(package))
        {
            byte[] bytes = await File.ReadAllBytesAsync(library, cancellationToken).ConfigureAwait(false);
            found.AddRange(PowerReader.Read(bytes, packageLibraries));
        }

        _powers[package.Name] = found;
        return found;
    }

    private IEnumerable<string> LibrariesOf(RestoredPackage package) => package.Assets
        .Where(asset => asset.Kind == "runtime" && asset.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && (asset.Rid is not null || !_framework.Contains(Path.GetFileNameWithoutExtension(asset.Source))))
        .Select(static asset => asset.Source).Distinct(StringComparer.Ordinal);

    private static bool IsBundledAsset(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return HandleLibrary.IsBundled(name)
            || name.Equals(HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase)
            || (name.EndsWith(".Checks", StringComparison.OrdinalIgnoreCase) && HandleLibrary.IsBundled(name[..^7]));
    }

    private static int RidOrder(string rid) => Array.IndexOf(RidsHere, rid);

    private static readonly string[] RidsHere = OperatingSystem.IsWindows()
        ? [RuntimeInformation.RuntimeIdentifier, "win-" + Processor, "win", "any"]
        : OperatingSystem.IsMacOS()
            ? [RuntimeInformation.RuntimeIdentifier, "osx-" + Processor, "osx", "unix", "any"]
            : RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal)
                ? [RuntimeInformation.RuntimeIdentifier, "linux-musl-" + Processor, "linux", "unix", "any"]
                : [RuntimeInformation.RuntimeIdentifier, "linux-" + Processor, "linux", "unix", "any"];

    private static string Processor => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    private static bool UsedForContracts(RestoredPackage package, IReadOnlyList<string> used,
        Dictionary<string, RestoredPackage> packages) =>
        used.Contains(package.Name, StringComparer.OrdinalIgnoreCase)
        || used.Any(name => packages.TryGetValue(name, out RestoredPackage? parent) && parent.References.Count == 0
            && parent.Dependencies.Contains(package.Name, StringComparer.OrdinalIgnoreCase));

    private async Task<HashSet<string>> FrameworkLibrariesAsync(CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Outcome<string> folder = await ReferencePack.LocateAsync(Project.Target, SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
        if (folder.Succeeded)
        {
            foreach (string library in Directory.EnumerateFiles(folder.Value, "*.dll"))
            {
                names.Add(Path.GetFileNameWithoutExtension(library));
            }
        }

        names.Add(Path.GetFileNameWithoutExtension(AgniCompiler.RuntimeLibraryName));
        return names;
    }

    private static PackagePreparation Refused(string problem) => new([problem], []);

    private static Diagnostic Error(DiagnosticCodeInfo code, PackageUse use, string message) =>
        new(code.Code, Severity.Error, message, use.Location);
}
