namespace Agni.Syntax;

public sealed partial class Parser
{
    private bool StartsLink()
    {
        if (Kind != TokenKind.Name || !string.Equals(TextOf(Current), FileRouteWords.Link, StringComparison.Ordinal))
        {
            return false;
        }

        return PeekKind(1) switch
        {
            TokenKind.TextLiteral or TokenKind.TextStart => true,
            TokenKind.Name => PeekKind(2) == TokenKind.OpenParen
                || (PeekKind(2) == TokenKind.Dot && PeekKind(3) == TokenKind.Name && PeekKind(4) == TokenKind.OpenParen),
            _ => false,
        };
    }

    private SyntaxNode ParseLink()
    {
        SyntaxToken word = Take();
        SyntaxElement target = Kind is TokenKind.TextLiteral or TokenKind.TextStart ? ParseText() : ParsePostfixOnly();
        return new SyntaxNode(SyntaxKind.LinkExpression, [word, target]);
    }
}
