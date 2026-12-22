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

        MarkMissingAndSkipped(tree.Root, [], 0, broken);
        MarkStatementsWithSkippedEnds(tree.Root, broken);
        return broken;
    }

    private static void MarkStatementsWithSkippedEnds(SyntaxNode node, HashSet<SyntaxNode> broken)
    {
        if (node.Kind == SyntaxKind.Block)
        {
            for (int i = 1; i < node.Children.Count; i++)
            {
                if (node.Children[i] is SyntaxNode { Kind: SyntaxKind.SkippedTokens }
                    && node.Children[i - 1] is SyntaxNode statement
                    && SyntaxFacts.IsStatement(statement.Kind))
                {
                    broken.Add(statement);
                    broken.UnionWith(statement.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind)));
                }
            }
        }

        if (node.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise && node.ChildNodes().Any(n => n.Kind == SyntaxKind.SkippedTokens))
        {
            broken.UnionWith(node.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind)));
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            MarkStatementsWithSkippedEnds(child, broken);
        }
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

    private static void MarkMissingAndSkipped(SyntaxNode node, List<SyntaxNode> path, int first, HashSet<SyntaxNode> broken)
    {
        bool isBlock = node.Kind == SyntaxKind.Block;
        if (isBlock)
        {
            first = path.Count;
        }
        else
        {
            path.Add(node);
            if (node.Kind == SyntaxKind.SkippedTokens || node.ChildTokens().Any(t => t.IsMissing))
            {
                for (int i = first; i < path.Count; i++)
                {
                    if (path[i].Kind != SyntaxKind.File)
                    {
                        broken.Add(path[i]);
                    }
                }
            }
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            MarkMissingAndSkipped(child, path, first, broken);
        }

        if (!isBlock)
        {
            path.RemoveAt(path.Count - 1);
        }
    }
}
