using Agni.Syntax;

namespace Agni.Semantics;

internal static class TreeReader
{
    public static bool IsExpression(SyntaxKind kind) => kind is
        SyntaxKind.LiteralExpression or SyntaxKind.TextExpression or SyntaxKind.CheckedTextExpression or SyntaxKind.NameExpression
        or SyntaxKind.ParenthesizedExpression or SyntaxKind.ListExpression or SyntaxKind.MapExpression
        or SyntaxKind.BinaryExpression or SyntaxKind.UnaryExpression or SyntaxKind.CallExpression
        or SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.TryExpression
        or SyntaxKind.IfExpression or SyntaxKind.OldExpression or SyntaxKind.MatchExpression
        or SyntaxKind.QuantifierExpression or SyntaxKind.ParallelExpression or SyntaxKind.ParallelForExpression or SyntaxKind.FunctionExpression
        or SyntaxKind.WithExpression or SyntaxKind.LibraryBlockExpression or SyntaxKind.ObsoleteBlockExpression or SyntaxKind.SkippedTokens or SyntaxKind.NotYetSupported;

    public static bool IsAlreadyReported(SyntaxNode node) =>
        node.Kind is SyntaxKind.SkippedTokens or SyntaxKind.NotYetSupported;

    public static SyntaxNode? FirstExpression(SyntaxNode node) =>
        node.ChildNodes().FirstOrDefault(n => IsExpression(n.Kind));

    public static IEnumerable<SyntaxNode> Expressions(SyntaxNode node) =>
        node.ChildNodes().Where(n => IsExpression(n.Kind));

    public static SyntaxToken? NameToken(SyntaxNode node) =>
        node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public static SyntaxToken? FirstTokenOf(SyntaxNode node, params TokenKind[] kinds) =>
        node.ChildTokens().FirstOrDefault(t => kinds.Contains(t.Kind));

    public static bool Has(SyntaxNode node, TokenKind kind) => node.ChildTokens().Any(t => t.Kind == kind && !t.IsMissing);

    public static IEnumerable<SyntaxNode> Statements(SyntaxNode block) => block.ChildNodes();

    public static SyntaxNode? LastStatement(SyntaxNode block) => block.ChildNodes().LastOrDefault();

    public static SyntaxNode? Block(SyntaxNode node) =>
        node.ChildNodes().LastOrDefault(n => n.Kind is SyntaxKind.Block or SyntaxKind.SkippedTokens);

    public static SyntaxToken? OperatorToken(SyntaxNode node) =>
        node.ChildTokens().FirstOrDefault(t => TokenFacts.IsOperatorOrPunctuation(t.Kind) || TokenFacts.IsKeyword(t.Kind));

    public static SyntaxNode Unwrap(SyntaxNode expression)
    {
        SyntaxNode current = expression;
        while (current.Kind == SyntaxKind.ParenthesizedExpression && FirstExpression(current) is { } inner)
        {
            current = inner;
        }

        return current;
    }

    public static bool IsSimpleOperand(SyntaxNode expression) => expression.Kind is
        SyntaxKind.NameExpression or SyntaxKind.CallExpression or SyntaxKind.ParenthesizedExpression
        or SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.TextExpression
        or SyntaxKind.LiteralExpression or SyntaxKind.CheckedTextExpression;
}
