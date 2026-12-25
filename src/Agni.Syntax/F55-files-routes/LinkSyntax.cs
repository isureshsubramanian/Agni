namespace Agni.Syntax;

public readonly record struct LinkSyntax
{
    public LinkSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.LinkExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Word => (SyntaxToken)Node.Children[0];

    public SyntaxNode Target => (SyntaxNode)Node.Children[1];

    public bool IsFile => Target.Kind is SyntaxKind.LiteralExpression or SyntaxKind.TextExpression;
}
