using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Emit;

public static class ForeignCheck
{
    public static bool HasBindings(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Root.ChildNodes().Any(n => n.Kind == SyntaxKind.ForeignDeclaration);
    }

    public static Task<CheckedFile> CheckAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken, DatabaseSettings? database = null) =>
        CheckAsync(tree, profile, dotnetRoot, PackageLibraries.Current, cancellationToken, database);

    internal static async Task<CheckedFile> CheckAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot,
        PackageLibrarySet libraries, CancellationToken cancellationToken, DatabaseSettings? database = null)
    {
        CheckedFile file = await CheckBindingsAsync(tree, profile, dotnetRoot, libraries, database, cancellationToken).ConfigureAwait(false);
        RouteRules.Check(file, profile.IsWeb);
        WebCallRules.Check(file, profile.IsWeb, profile.WebCalls, profile.IsLibrary);
        FileRouteRules.Check(file, profile.SiteFolder, cancellationToken);
        WebTestRules.Check(file, profile.IsWeb, profile.WebCalls);
        return file;
    }

    private static async Task<CheckedFile> CheckBindingsAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot,
        PackageLibrarySet libraries, DatabaseSettings? database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(profile);
        if (!HasBindings(tree))
        {
            return await DeepWork.RunAsync(() => Checker.Check(tree, null, database, profile.IsWeb, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        Outcome<string> folder = await ReferencePack.LocateAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        Outcome<IReadOnlyList<string>> web = await WebLibraries.ReferencesAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!folder.Succeeded || !web.Succeeded)
        {
            return await DeepWork.RunAsync(() => Checker.Check(tree, null, database, profile.IsWeb, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        using ReferenceSet references = await PackageLibraries.OpenReferencesAsync(folder.Value, libraries, web.Value, cancellationToken).ConfigureAwait(false);
        return await DeepWork.RunAsync(() => Checker.Check(tree, references, database, profile.IsWeb, cancellationToken), cancellationToken).ConfigureAwait(false);
    }
}
