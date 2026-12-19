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

    public static async Task<CheckedFile> CheckAsync(SyntaxTree tree, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(profile);
        if (!HasBindings(tree))
        {
            return Checker.Check(tree);
        }

        Outcome<string> folder = await ReferencePack.LocateAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!folder.Succeeded)
        {
            return Checker.Check(tree);
        }

        using ReferenceSet references = await ReferenceSet.OpenAsync(folder.Value, cancellationToken).ConfigureAwait(false);
        return Checker.Check(tree, references);
    }
}
