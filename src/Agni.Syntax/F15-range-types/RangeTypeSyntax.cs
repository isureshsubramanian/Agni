namespace Agni.Syntax;

public readonly record struct RangeTypeSyntax
{
    public RangeTypeSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TypeDeclaration);

    public SyntaxNode Node { get; }

    public bool IsPublic => Node.ChildToken(TokenKind.PubKeyword) is not null;

    public SyntaxToken? Name
    {
        get
        {
            bool afterKeyword = false;
            foreach (SyntaxToken token in Node.ChildTokens())
            {
                if (afterKeyword)
                {
                    return token.Kind is TokenKind.Name or TokenKind.TypeName || token.IsMissing ? token : null;
                }

                afterKeyword = token.Kind == TokenKind.TypeKeyword;
            }

            return null;
        }
    }

    public SyntaxNode? Base => Node.ChildNode(SyntaxKind.TypeReference);

    public SyntaxToken? Where => Node.ChildToken(TokenKind.WhereKeyword);

    public SyntaxNode? Rule => Node.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind));
}
