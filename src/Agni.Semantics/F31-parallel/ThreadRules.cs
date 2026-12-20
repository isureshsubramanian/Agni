using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal enum TaskUse
{
    Read,
    Frozen,
    HandedOver,
    Changed,
}

internal static class ThreadRules
{
    public static SyntaxNode? ParallelTarget(SyntaxNode? expression)
    {
        if (expression is null)
        {
            return null;
        }

        SyntaxNode inner = TreeReader.Unwrap(expression);
        if (inner.Kind == SyntaxKind.UnaryExpression && inner.ChildTokens().FirstOrDefault()?.Kind == TokenKind.AwaitKeyword
            && TreeReader.FirstExpression(inner) is { } awaited)
        {
            inner = TreeReader.Unwrap(awaited);
        }

        return IsParallel(inner) ? inner : null;
    }

    public static bool IsParallel(SyntaxNode node) =>
        node.Kind is SyntaxKind.ParallelExpression or SyntaxKind.ParallelForExpression;

    public static bool Inside(TextSpan outer, TextSpan inner) =>
        inner.Start >= outer.Start && inner.End <= outer.End;

    public static IEnumerable<SyntaxNode> TaskNodes(SyntaxNode root)
    {
        var pending = new Stack<SyntaxNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            SyntaxNode node = pending.Pop();
            yield return node;
            foreach (SyntaxNode child in node.ChildNodes().Reverse())
            {
                if (child.Kind != SyntaxKind.FunctionExpression && !IsParallel(child))
                {
                    pending.Push(child);
                }
            }
        }
    }

    public static Dictionary<SyntaxNode, TaskUse> Uses(SyntaxNode root)
    {
        var uses = new Dictionary<SyntaxNode, TaskUse>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode node in TaskNodes(root))
        {
            switch (node.Kind)
            {
                case SyntaxKind.UnaryExpression when node.ChildTokens().FirstOrDefault()?.Kind == TokenKind.FrozenKeyword:
                    Mark(uses, RootName(TreeReader.FirstExpression(node)), TaskUse.Frozen);
                    break;
                case SyntaxKind.Argument:
                    MarkArgument(uses, new ArgumentSyntax(node));
                    break;
                case SyntaxKind.AssignmentStatement:
                    Mark(uses, RootName(node.ChildNodes().FirstOrDefault()), TaskUse.Changed);
                    break;
                case SyntaxKind.MutCallStatement:
                    if (TreeReader.FirstExpression(node) is { } changing
                        && TreeReader.Unwrap(changing) is { Kind: SyntaxKind.CallExpression } call
                        && call.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } callee)
                    {
                        Mark(uses, RootName(TreeReader.FirstExpression(callee)), TaskUse.Changed);
                    }

                    break;
                default:
                    break;
            }
        }

        return uses;
    }

    private static void MarkArgument(Dictionary<SyntaxNode, TaskUse> uses, ArgumentSyntax argument)
    {
        if (argument.Marker is not { IsMissing: false } marker || argument.Node.Children.Count == 0)
        {
            return;
        }

        SyntaxNode value = argument.Value;
        if (marker.Kind == TokenKind.MutKeyword)
        {
            Mark(uses, RootName(value), TaskUse.Changed);
        }
        else if (TreeReader.Unwrap(value) is { Kind: SyntaxKind.NameExpression } handed)
        {
            Mark(uses, handed, TaskUse.HandedOver);
        }
        else
        {
            Mark(uses, RootName(value), TaskUse.Changed);
        }
    }

    private static void Mark(Dictionary<SyntaxNode, TaskUse> uses, SyntaxNode? name, TaskUse use)
    {
        if (name is null)
        {
            return;
        }

        if (!uses.TryGetValue(name, out TaskUse earlier) || earlier < use)
        {
            uses[name] = use;
        }
    }

    private static SyntaxNode? RootName(SyntaxNode? expression)
    {
        if (expression is null)
        {
            return null;
        }

        SyntaxNode node = TreeReader.Unwrap(expression);
        while (node.Kind is SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression && TreeReader.FirstExpression(node) is { } target)
        {
            node = TreeReader.Unwrap(target);
        }

        return node.Kind == SyntaxKind.NameExpression ? node : null;
    }
}
