using Agni.Metadata;
using Agni.Syntax;

namespace Agni.Semantics;

public static class Checker
{
    public static CheckedFile Check(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return new FileChecker(tree).Run();
    }

    public static CheckedFile Check(SyntaxTree tree, ReferenceSet references)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(references);
        return new FileChecker(tree) { References = references }.Run();
    }
}
