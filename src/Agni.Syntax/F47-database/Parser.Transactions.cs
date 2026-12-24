namespace Agni.Syntax;

public sealed partial class Parser
{
    private const string TransactionWord = "transaction";

    private bool StartsTransaction() =>
        Kind == TokenKind.Name && PeekKind(1) == TokenKind.Name && PeekKind(2) == TokenKind.OpenBrace
        && string.Equals(TextOf(Current), TransactionWord, StringComparison.Ordinal);

    private SyntaxNode ParseTransaction()
    {
        SyntaxToken word = Take();
        var database = new SyntaxNode(SyntaxKind.NameExpression, [Take()]);
        return new SyntaxNode(SyntaxKind.TransactionExpression, [word, database, ParseBlock()]);
    }
}
