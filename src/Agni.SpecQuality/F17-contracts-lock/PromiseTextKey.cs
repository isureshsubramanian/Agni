using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class PromiseTextKey
{
    public static string Bind(string key, string text) => Meaning.Hash(key + "\n" + text);

    public static string? FromLegacyText(string text, string? origin, bool requireContextFree, bool canHaveFields) =>
        FromLegacyText(text, origin, requireContextFree, canHaveFields, out _);

    public static string? FromLegacyText(string text, string? origin, bool requireContextFree, bool canHaveFields, out bool readable)
    {
        readable = false;
        ArgumentNullException.ThrowIfNull(text);
        if (origin is not null)
        {
            string? suffix = new[] { origin, origin[(origin.LastIndexOf('.') + 1)..] }
                .Select(name => " (from " + name + ")")
                .FirstOrDefault(ending => text.EndsWith(ending, StringComparison.Ordinal));
            if (suffix is null)
            {
                return null;
            }

            text = text[..^suffix.Length];
        }

        SyntaxTree tree = Parser.Parse(new SourceFile("promise.agni", "fn entry() -> Int\n    " + text + "\n{}\n"));
        SyntaxNode? condition = tree.Root.ChildNode(SyntaxKind.FunctionDeclaration)?.ChildNode(SyntaxKind.Promise) is { } line
            ? new PromiseSyntax(line).Condition : null;
        if (condition is null)
        {
            return null;
        }

        if (tree.Diagnostics.Count > 0)
        {
            LexedFile flattened = Lexer.Lex(new SourceFile("promise.agni", text));
            readable = flattened.Diagnostics.Count == 0
                && !text.Contains('\n') && !text.Contains('\r')
                && condition.DescendantNodesAndSelf().Any(node => node.Kind == SyntaxKind.MatchExpression)
                && flattened.Tokens.Any(token => token.Kind == TokenKind.CloseBrace)
                && flattened.Tokens.Count(token => token.Kind == TokenKind.FatArrow) > 1;
            return null;
        }

        readable = true;

        if (requireContextFree && condition.DescendantNodesAndSelf().Any(node =>
            node.Kind is SyntaxKind.CallExpression or SyntaxKind.FieldAccessExpression
            || (canHaveFields && node.Kind == SyntaxKind.NameExpression)))
        {
            return null;
        }

        return Meaning.Key(tree, null, [condition]);
    }
}
