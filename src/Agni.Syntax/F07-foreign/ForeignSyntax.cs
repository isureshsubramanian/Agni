namespace Agni.Syntax;

public readonly record struct ForeignSyntax
{
    public ForeignSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ForeignDeclaration);

    public SyntaxNode Node { get; }

    public SyntaxElement? TypeName =>
        Node.Children.FirstOrDefault(c => c is SyntaxNode { Kind: SyntaxKind.LiteralExpression or SyntaxKind.TextExpression }
            || c is SyntaxToken { Kind: TokenKind.TextLiteral });

    public string? TypeNameText =>
        TypeName is SyntaxNode { Kind: SyntaxKind.LiteralExpression } literal && literal.ChildTokens().FirstOrDefault() is { IsMissing: false } token
            ? token.Token.TextValue
            : null;

    public SyntaxNode? Body => Node.ChildNode(SyntaxKind.Block);

    public IEnumerable<SyntaxNode> Bindings =>
        Body?.ChildNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration) ?? [];
}
