namespace Agni.Syntax;

public readonly record struct ParameterSourceSyntax
{
    public ParameterSourceSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ParameterSource);

    public SyntaxNode Node { get; }

    public SyntaxToken Word => (SyntaxToken)Node.Children[0];

    public SyntaxToken? HeaderName => Node.ChildToken(TokenKind.TextLiteral);

    public bool IsForm => HeaderName is null;

    public static ParameterSourceSyntax? Of(SyntaxNode parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return parameter.ChildNode(SyntaxKind.ParameterSource) is { } source ? new ParameterSourceSyntax(source) : null;
    }
}
