using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal static class PropertyReading
{
    private const string InOrder = "is in order";

    private const string SameItems = "has exactly the same items as";

    public static string? Read(SyntaxTree tree, SyntaxNode node, Func<SyntaxNode, string> read, CheckedFile? checkedFile)
    {
        if (Parts(tree, node) is not { } call)
        {
            return null;
        }

        return call.Name switch
        {
            "is_sorted" when call.Arguments.Length == 1 => read(call.Arguments[0]) + " " + Order(call.Arguments[0], checkedFile),
            "same_items" when call.Arguments.Length == 2 => read(call.Arguments[0]) + " " + SameItems + " " + read(call.Arguments[1]),
            _ => null,
        };
    }

    public static string? Pair(SyntaxTree tree, SyntaxNode left, SyntaxNode right, Func<SyntaxNode, string> read, CheckedFile? checkedFile)
    {
        if (Parts(tree, Strip(left)) is not { Name: "is_sorted", Arguments: [var sorted] }
            || Parts(tree, Strip(right)) is not { Name: "same_items", Arguments: [var first, var second] }
            || !string.Equals(Formatter.OneLine(tree, sorted), Formatter.OneLine(tree, first), StringComparison.Ordinal))
        {
            return null;
        }

        return read(sorted) + " " + Order(sorted, checkedFile) + " and " + SameItems + " " + read(second);
    }

    private static string Order(SyntaxNode values, CheckedFile? checkedFile) =>
        checkedFile?.TypeOf(values) is { Kind: TypeKind.List, Element: { } item }
        && NamedProperties.Unranged(item).Kind == TypeKind.FloatType
            ? NamedProperties.FloatOrderReading
            : InOrder;

    private static SyntaxNode Strip(SyntaxNode node)
    {
        SyntaxNode current = node;
        while (current.Kind == SyntaxKind.ParenthesizedExpression)
        {
            current = current.ChildNodes().First();
        }

        return current;
    }

    private static (string Name, SyntaxNode[] Arguments)? Parts(SyntaxTree tree, SyntaxNode node)
    {
        if (node.Kind != SyntaxKind.CallExpression)
        {
            return null;
        }

        var call = new CallSyntax(node);
        if (call.Callee.Kind != SyntaxKind.NameExpression)
        {
            return null;
        }

        ArgumentSyntax[] arguments = [.. call.Arguments];
        if (arguments.Any(static a => a.Label is not null || a.Marker is not null))
        {
            return null;
        }

        string name = Formatter.OneLine(tree, call.Callee);
        return name is "is_sorted" or "same_items" ? (name, [.. arguments.Select(static a => a.Value)]) : null;
    }
}
