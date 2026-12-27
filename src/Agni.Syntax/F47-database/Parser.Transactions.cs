namespace Agni.Syntax;

public sealed partial class Parser
{
    private const string TransactionWord = "transaction";

    private bool StartsTransaction() =>
        Kind == TokenKind.Name && PeekKind(1) == TokenKind.Name && PeekKind(2) == TokenKind.OpenBrace
        && string.Equals(TextOf(Current), TransactionWord, StringComparison.Ordinal);

    private bool StartsLibraryBlock() =>
        Kind == TokenKind.Name && PeekKind(1) == TokenKind.Dot && PeekKind(2) == TokenKind.Name && PeekKind(3) == TokenKind.Name && PeekKind(4) == TokenKind.OpenBrace;

    private SyntaxNode ParseLibraryBlock()
    {
        SyntaxToken module = Take();
        SyntaxToken dot = Take();
        SyntaxToken word = Take();
        var handle = new SyntaxNode(SyntaxKind.NameExpression, [Take()]);
        return new SyntaxNode(SyntaxKind.LibraryBlockExpression, [module, dot, word, handle, ParseBlock()]);
    }

    private SyntaxNode ParseTransaction()
    {
        SyntaxToken word = Take();
        var database = new SyntaxNode(SyntaxKind.NameExpression, [Take()]);
        return new SyntaxNode(SyntaxKind.LibraryBlockExpression, [word, database, ParseBlock()]);
    }
}
