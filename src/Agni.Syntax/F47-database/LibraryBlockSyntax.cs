namespace Agni.Syntax;

public readonly record struct LibraryBlockSyntax
{
    public LibraryBlockSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.LibraryBlockExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[2];

    public SyntaxToken Module => (SyntaxToken)Node.Children[0];

    public SyntaxNode Handle => SyntaxFacts.NodeAt(Node, -2);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}
