using Agni.Metadata;

namespace Agni.Emit;

public sealed class PackageLibrarySet
{
    public IReadOnlyList<string> References { get; private set; } = [];

    public IReadOnlyList<string> Runtime { get; private set; } = [];

    public bool IsEmpty => References.Count == 0 && Runtime.Count == 0;

    public void Use(IReadOnlyList<string> references, IReadOnlyList<string> runtime)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(runtime);
        References = [.. references];
        Runtime = [.. runtime];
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

    internal static Task CopyRuntimeAsync(string outputFolder, CancellationToken cancellationToken) =>
        CopyRuntimeAsync(outputFolder, Current, cancellationToken);

    internal static async Task CopyRuntimeAsync(string outputFolder, PackageLibrarySet libraries, CancellationToken cancellationToken)
    {
        foreach (string library in libraries.Runtime)
        {
            string target = Path.Combine(outputFolder, Path.GetFileName(library));
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(library), StringComparison.Ordinal))
            {
                continue;
            }

            var source = new FileStream(library, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (source.ConfigureAwait(false))
            {
                var copy = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (copy.ConfigureAwait(false))
                {
                    await source.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
