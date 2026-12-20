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

    public static Task<CheckedFile> CheckAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken) =>
        CheckAsync(tree, profile, dotnetRoot, PackageLibraries.Current, cancellationToken);

    internal static async Task<CheckedFile> CheckAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot,
        PackageLibrarySet libraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(profile);
        if (!HasBindings(tree))
        {
            return await DeepWork.RunAsync(() => Checker.Check(tree), cancellationToken).ConfigureAwait(false);
        }

        Outcome<string> folder = await ReferencePack.LocateAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!folder.Succeeded)
        {
            return await DeepWork.RunAsync(() => Checker.Check(tree), cancellationToken).ConfigureAwait(false);
        }

        using ReferenceSet references = await PackageLibraries.OpenReferencesAsync(folder.Value, libraries, cancellationToken).ConfigureAwait(false);
        return await DeepWork.RunAsync(() => Checker.Check(tree, references), cancellationToken).ConfigureAwait(false);
    }
}
