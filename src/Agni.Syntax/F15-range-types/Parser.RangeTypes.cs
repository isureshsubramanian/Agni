namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseRangeType(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        children.Add(Take());
        if (!TryTakeReservedWordAsName(children, "a type", TokenKind.Equal, TokenKind.NewLine))
        {
            children.Add(ExpectName());
        }

        children.Add(Expect(TokenKind.Equal));
        children.Add(ParseType());
        if (Kind == TokenKind.WhereKeyword)
        {
            children.Add(Take());
            children.Add(ParseExpression());
        }

        return new SyntaxNode(SyntaxKind.TypeDeclaration, children);
    }
}
