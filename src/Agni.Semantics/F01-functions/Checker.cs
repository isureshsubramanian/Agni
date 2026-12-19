using Agni.Metadata;
using Agni.Syntax;

namespace Agni.Semantics;

public static class Checker
{
    public static CheckedFile Check(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return Run(tree, null);
    }

    public static CheckedFile Check(SyntaxTree tree, ReferenceSet references)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(references);
        return Run(tree, references);
    }

    private static CheckedFile Run(SyntaxTree tree, ReferenceSet? references)
    {
        var plain = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        while (true)
        {
            var checker = new FileChecker(tree) { References = references, PlainVars = plain };
            CheckedFile file = checker.Run();
            if (checker.RangeVarsNotKept.Count == 0)
            {
                return file;
            }

            plain.UnionWith(checker.RangeVarsNotKept);
        }
    }
}
