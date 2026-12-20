namespace Agni.Syntax;

public readonly record struct KeeperSyntax
{
    public KeeperSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.KeeperDeclaration);

    public SyntaxNode Node { get; }

    public bool IsPublic => Node.ChildToken(TokenKind.PubKeyword) is not null;

    public SyntaxToken Keyword => Node.ChildToken(TokenKind.KeeperKeyword)!;

    public SyntaxToken? Name => Node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public IEnumerable<KeeperFieldSyntax> Fields =>
        Node.ChildNodes().Where(n => n.Kind == SyntaxKind.KeeperField).Select(n => new KeeperFieldSyntax(n));

    public IEnumerable<SyntaxNode> Invariants => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.KeeperInvariant);

    public IEnumerable<FunctionSyntax> Functions =>
        Node.ChildNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration).Select(n => new FunctionSyntax(n));
}

public readonly record struct KeeperFieldSyntax
{
    public KeeperFieldSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.KeeperField);

    public SyntaxNode Node { get; }

    public SyntaxToken? Name => Node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public SyntaxNode? Type => Node.ChildNode(SyntaxKind.TypeReference);
}

public readonly record struct WithSyntax
{
    public WithSyntax(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind is not (SyntaxKind.WithStatement or SyntaxKind.WithExpression))
        {
            throw new ArgumentException($"Expected a with statement or expression but got {node.Kind}.", nameof(node));
        }

        Node = node;
    }

    public SyntaxNode Node { get; }

    public bool IsExpression => Node.Kind == SyntaxKind.WithExpression;

    public IEnumerable<SyntaxNode> Targets => Node.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind));

    public SyntaxNode? Body => Node.ChildNode(SyntaxKind.Block);
}
