namespace Agni.Syntax;

public readonly record struct RouteLineSyntax
{
    public RouteLineSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.RouteLine);

    public SyntaxNode Node { get; }

    public SyntaxToken Method => (SyntaxToken)Node.Children[0];

    public SyntaxNode Address => (SyntaxNode)Node.Children[1];

    public SyntaxNode? Access => Node.ChildNode(SyntaxKind.RouteAccess);

    public SyntaxNode? Needs => Node.ChildNode(SyntaxKind.RouteNeeds);

    public SyntaxNode? Limits => Node.ChildNode(SyntaxKind.RouteLimits);

    public bool IsBroken => Node.ChildNode(SyntaxKind.SkippedTokens) is not null;

    public static RouteLineSyntax? Of(SyntaxNode function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Kind == SyntaxKind.FunctionDeclaration && function.ChildNode(SyntaxKind.RouteLine) is { } line ? new RouteLineSyntax(line) : null;
    }

    public static int AfterRoute(SyntaxNode declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return Of(declaration) is null
            ? declaration.Span.Start
            : declaration.Children.First(static child => child is not (SyntaxNode { Kind: SyntaxKind.RouteLine } or SyntaxToken { Kind: TokenKind.NewLine })).Span.Start;
    }
}
