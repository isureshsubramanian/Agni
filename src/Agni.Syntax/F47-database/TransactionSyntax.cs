namespace Agni.Syntax;

public readonly record struct LibraryBlockSyntax
{
    public LibraryBlockSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.LibraryBlockExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[Module is null ? 0 : 2];

    public SyntaxToken? Module => Node.Children.Count == 5 ? (SyntaxToken)Node.Children[0] : null;

    public SyntaxNode Database => SyntaxFacts.NodeAt(Node, -2);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}
