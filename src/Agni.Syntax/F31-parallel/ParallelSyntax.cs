namespace Agni.Syntax;

public readonly record struct ParallelSyntax
{
    public ParallelSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ParallelExpression);

    public SyntaxNode Node { get; }

    public IEnumerable<SyntaxNode> Items => Node.ChildNodes().Where(static child => SyntaxFacts.IsExpression(child.Kind) && child.Kind != SyntaxKind.SkippedTokens);
}

public readonly record struct ParallelForSyntax
{
    public ParallelForSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ParallelForExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Name => (SyntaxToken)Node.Children[2];

    public SyntaxNode Source => SyntaxFacts.NodeAt(Node, 4);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct LetPatternSyntax
{
    public LetPatternSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.LetPattern);

    public SyntaxNode Node { get; }

    public IReadOnlyList<SyntaxToken> Parts =>
        [.. Node.ChildTokens().Where(static token => !token.IsMissing && token.Kind is TokenKind.Name or TokenKind.TypeName or TokenKind.Underscore)];
}
