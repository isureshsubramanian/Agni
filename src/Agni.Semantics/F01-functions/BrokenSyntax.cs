using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal static class BrokenSyntax
{
    public static HashSet<SyntaxNode> Find(SyntaxTree tree)
    {
        var broken = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (Diagnostic diagnostic in tree.Diagnostics)
        {
            if (diagnostic.Severity == Severity.Error)
            {
                MarkAround(tree.Root, diagnostic.Location.Span, broken);
            }
        }

        MarkMissingAndSkipped(tree.Root, [], broken);
        return broken;
    }

    private static void MarkAround(SyntaxNode root, TextSpan span, HashSet<SyntaxNode> broken)
    {
        var path = new List<SyntaxNode>();
        SyntaxNode current = root;
        while (true)
        {
            SyntaxNode? inner = current.ChildNodes().FirstOrDefault(child => Contains(child.Span, span));
            if (inner is null)
            {
                break;
            }

            if (inner.Kind == SyntaxKind.Block)
            {
                path.Clear();
            }
            else
            {
                path.Add(inner);
            }

            current = inner;
        }

        broken.UnionWith(path);
    }

    private static bool Contains(TextSpan outer, TextSpan span) =>
        span.Length == 0
            ? outer.Start < span.Start && span.Start < outer.End
            : outer.Start <= span.Start && span.End <= outer.End;

    private static void MarkMissingAndSkipped(SyntaxNode node, List<SyntaxNode> path, HashSet<SyntaxNode> broken)
    {
        bool isBlock = node.Kind == SyntaxKind.Block;
        List<SyntaxNode> below = isBlock ? [] : [.. path, node];
        if (!isBlock && (node.Kind == SyntaxKind.SkippedTokens || node.ChildTokens().Any(t => t.IsMissing)))
        {
            broken.UnionWith(below.Where(n => n.Kind != SyntaxKind.File));
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            MarkMissingAndSkipped(child, below, broken);
        }
    }
}
