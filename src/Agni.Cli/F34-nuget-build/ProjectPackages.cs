using System.Runtime.InteropServices;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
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

    public ProjectPackages(ProjectFile project, string fullPath, string shownPath, string text, PackageLibrarySet libraries)
    {
        Project = project;
        FullPath = fullPath;
        ShownPath = shownPath;
        Text = text;
        Libraries = libraries;
    }

    public bool ChecksUnusedPackages { get; init; }

    public IReadOnlyList<string> SafetyNotices { get; private set; } = [];

    public IReadOnlyList<PackagePart> Parts { get; private set; } = [];

    public ProjectFile Project { get; }

    public string FullPath { get; }

    public string ShownPath { get; }

    public string Text { get; }

    public PackageLibrarySet Libraries { get; }

    public IReadOnlyList<RestoredPackage> Reached { get; private set; } = [];

    public IReadOnlyList<UsedLibrary> Contracts { get; private set; } = [];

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

    public bool KeepsLock { get; set; }

    public Task<PackagePreparation> PrepareAsync(IReadOnlyList<string> used, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(used);
        lock (_gate)
        {
            _prepared ??= RestoreAsync(used, cancellationToken);
            return _prepared;
        }
    }

    private async Task<PackagePreparation> RestoreAsync(IReadOnlyList<string> used, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(FullPath) ?? ".";
        string lockPath = Path.Combine(folder, PackageLock.FileName);
        string shownLock = ShownPaths.Slashes(Path.Join(Path.GetDirectoryName(ShownPath) ?? string.Empty, PackageLock.FileName));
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

        RestoreOutcome restored = await PackageRestore.RestoreAsync(Project, folder, ShownPath, Text, cancellationToken).ConfigureAwait(false);
        if (restored.Problems.Count > 0)
        {
            return new PackagePreparation(restored.Problems, []);
        }

        IReadOnlyList<string> changed = PackageLock.CheckHashes(shownLock, locked.Packages, restored.Packages);
        if (changed.Count > 0)
        {
            return new PackagePreparation(changed, []);
        }

        try
        {
            PackageApproval[] approvals = await PackageSafety.ReadApprovalsAsync(Path.Combine(folder, PackageSafety.ApprovalFile),
                DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            PackageSafetyResult safety = await PackageSafety.Default.CheckAsync(folder, restored.Packages, approvals, cancellationToken).ConfigureAwait(false);
            SafetyNotices = safety.Notices;
            if (safety.Problems.Length > 0)
            {
                return new PackagePreparation(safety.Problems, []);
            }

            Parts = safety.Parts;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return Refused(exception is InvalidDataException ? exception.Message : $"{PackageSafety.ApprovalFile} could not be used. {exception.Message}");
        }

        string newLock = PackageLock.Write(restored.Packages.Select(static p => (p.Name, p.Version, p.Hash)));
        if (!KeepsLock && !string.Equals(newLock, lockText, StringComparison.Ordinal))
        {
            try
            {
                string guard = Path.Combine(folder, ".agni", "add.lock");
                using var commit = new FileStream(guard, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                string? current = File.Exists(lockPath) ? await File.ReadAllTextAsync(lockPath, Utf8NoMark, cancellationToken).ConfigureAwait(false) : null;
                string projectText = await File.ReadAllTextAsync(FullPath, Utf8NoMark, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(projectText, Text.TrimStart('\uFEFF'), StringComparison.Ordinal)
                    || (!string.Equals(current, lockText, StringComparison.Ordinal) && !string.Equals(current, newLock, StringComparison.Ordinal)))
                {
                    return Refused($"The project or {PackageLock.FileName} changed during restore. Run Agni again.");
                }

                string staged = lockPath + "." + Guid.NewGuid().ToString("N");
                try
                {
                    await File.WriteAllTextAsync(staged, newLock, Utf8NoMark, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(staged, lockPath, overwrite: true);
                }
                finally
                {
                    File.Delete(staged);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Refused(PackageLock.Problem(DiagnosticCodes.PackageRestoreFailed, shownLock, 1, $"agni.lock could not be written: {exception.Message}"));
            }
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

        string[] withoutLibrary = [.. used.Where(name => byName.TryGetValue(name, out RestoredPackage? p) && p.References.Count == 0 && p.Dependencies.Count == 0)];
        HashSet<string> framework = await FrameworkLibrariesAsync(cancellationToken).ConfigureAwait(false);
        var references = new Dictionary<string, (string Path, string Package)>(StringComparer.OrdinalIgnoreCase);
        var runtime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (RestoredPackage package in reached.OrderBy(static p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (string library in package.References)
            {
                string name = Path.GetFileNameWithoutExtension(library);
                if (framework.Contains(name))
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
                if (!framework.Contains(name))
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
            reached.Where(p => UsedForContracts(p, used, byName)), ShownPath, reached);
        if (contractProblems.Count > 0)
        {
            return new PackagePreparation(contractProblems, []);
        }

        Contracts = contracts;
        Reached = reached;
        foreach (UsedLibrary contract in contracts)
        {
            string name = Path.GetFileNameWithoutExtension(contract.RuntimePath);
            if (references.ContainsKey(name))
            {
                references[name] = (contract.RuntimePath, contract.Module.Package);
            }
        }

        string[] runtimePaths = [.. runtime.Values.Order(StringComparer.Ordinal)];
        Libraries.Use([.. references.Values.Select(static r => r.Path).Order(StringComparer.Ordinal)], runtimePaths);
        if (reached.SelectMany(static p => p.Assets).Any(static a => a.Rid is not null || a.Kind == "native"
            || (a.Kind == "runtime" && !a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))
        {
            var copiedRuntime = runtimePaths.ToHashSet(StringComparer.Ordinal);
            Libraries.UsePortableRuntime([.. reached.Select(p => new PackageRuntimeGroup(p.Name, p.Version,
                [.. p.Assets.Where(a => a.Rid is not null || a.Kind != "runtime"
                    || !a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || copiedRuntime.Contains(a.Source))]))]);
        }

        PackageRuntimeAsset[] here = [.. reached.SelectMany(static p => p.Assets).Where(static a => a.Rid is not null && RidOrder(a.Rid) >= 0)
            .OrderBy(static a => RidOrder(a.Rid!))];
        ForeignLibraries.Register(
            [.. here.Where(static a => a.Kind == "runtime" && a.Source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(static a => a.Source), .. runtimePaths],
            here.Where(static a => a.Kind == "native").Select(static a => a.Source));
        return new PackagePreparation([], withoutLibrary);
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

        Outcome<IReadOnlyList<string>> web = await WebLibraries.ReferencesAsync(Project.Target, SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
        if (web.Succeeded)
        {
            names.UnionWith(web.Value.Select(Path.GetFileNameWithoutExtension).OfType<string>());
        }

        names.Add(Path.GetFileNameWithoutExtension(AgniCompiler.RuntimeLibraryName));
        return names;
    }

    private static PackagePreparation Refused(string problem) => new([problem], []);

    private static Diagnostic Error(DiagnosticCodeInfo code, PackageUse use, string message) =>
        new(code.Code, Severity.Error, message, use.Location);
}
