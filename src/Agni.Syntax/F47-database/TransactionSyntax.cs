namespace Agni.Syntax;

public readonly record struct TransactionSyntax
{
    public TransactionSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TransactionExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[0];

    public SyntaxNode Database => SyntaxFacts.NodeAt(Node, 1);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}
