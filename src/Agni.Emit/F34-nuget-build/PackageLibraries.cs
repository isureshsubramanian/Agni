using Agni.Metadata;

namespace Agni.Emit;

public sealed class PackageLibrarySet
{
    public IReadOnlyList<string> References { get; private set; } = [];

    public IReadOnlyList<string> Runtime { get; private set; } = [];

    internal IReadOnlyList<PackageRuntimeGroup> PortableRuntime { get; private set; } = [];

    public void UsePortableRuntime(IReadOnlyList<PackageRuntimeGroup> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        PortableRuntime = [.. packages];
    }

    public IReadOnlyList<string> DatabasePackages { get; private set; } = [];

    public bool NeedsCultures => PackageRuntime.NeedsCultures(PortableRuntime);

    public bool IsEmpty => References.Count == 0 && Runtime.Count == 0 && PortableRuntime.Count == 0 && DatabasePackages.Count == 0;

    public void Use(IReadOnlyList<string> references, IReadOnlyList<string> runtime, IReadOnlyList<string>? databasePackages = null)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(runtime);
        References = [.. references];
        Runtime = [.. runtime];
        DatabasePackages = [.. databasePackages ?? []];
        PortableRuntime = [];
    }
}

public static class PackageLibraries
{
    private static readonly AsyncLocal<PackageLibrarySet?> Chosen = new();

    private static readonly PackageLibrarySet None = new();

    public static PackageLibrarySet Current => Chosen.Value ?? None;

    public static PackageLibrarySet Begin()
    {
        var set = new PackageLibrarySet();
        Chosen.Value = set;
        return set;
    }

    internal static async Task<ReferenceSet> OpenReferencesAsync(string folder, PackageLibrarySet libraries, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> extra = libraries.References;
        if (extra.Count > 0)
        {
            ReferenceSetBuildResult built = await Task.Run(() => ReferenceSets.Build(new LibraryPaths(folder, extra)), cancellationToken).ConfigureAwait(false);
            if (built.References is { } references)
            {
                return references;
            }
        }

        return await ReferenceSet.OpenAsync(folder, cancellationToken).ConfigureAwait(false);
    }

    internal static IReadOnlyList<string> CatalogLibraries(string runtimeLibraryPath) =>
        CatalogLibraries(runtimeLibraryPath, Current);

    internal static IReadOnlyList<string> CatalogLibraries(string runtimeLibraryPath, PackageLibrarySet libraries) =>
        [runtimeLibraryPath, .. libraries.References];

    internal static async Task<IReadOnlyList<string>> CopyRuntimeAsync(string outputFolder, string writeFolder, string programPath,
        TargetProfile profile, PackageLibrarySet libraries, CancellationToken cancellationToken)
    {
        var files = libraries.Runtime.ToDictionary(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        foreach (PackageRuntimeAsset asset in libraries.PortableRuntime.SelectMany(static package => package.Assets))
        {
            if (!files.TryAdd(asset.LocalPath, asset.Source)
                && !string.Equals(files[asset.LocalPath], asset.Source, StringComparison.Ordinal))
            {
                throw new PackageRuntimeConflictException();
            }
        }

        foreach ((string localPath, string source) in files)
        {
            string target = Path.Combine(outputFolder, localPath);
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(source), StringComparison.Ordinal))
            {
                continue;
            }

            await OutputFiles.CopyRuntimeAsync(source, Path.Combine(writeFolder, localPath), cancellationToken).ConfigureAwait(false);
        }

        List<string> output = [.. files.Keys.Order(StringComparer.Ordinal)];
        if (libraries.PortableRuntime.Count > 0)
        {
            await PackageRuntime.WriteAsync(writeFolder, programPath, profile, libraries.PortableRuntime, cancellationToken).ConfigureAwait(false);
            output.Add(PackageRuntime.ManifestName(programPath));
        }

        return output;
    }
}

internal sealed class PackageRuntimeConflictException()
    : InvalidOperationException("Packages need different runtime files at the same location. Choose compatible package versions.");
