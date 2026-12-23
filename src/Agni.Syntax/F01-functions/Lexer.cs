using Agni.Diagnostics;

namespace Agni.Syntax;

public static class Lexer
{
    public static LexedFile Lex(SourceFile file) => Lex(file, CancellationToken.None);

    internal static LexedFile Lex(SourceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        var scanner = new TokenScanner(file, cancellationToken);
        List<Token> raw = scanner.Scan();
        List<Token> withStatementEnds = StatementEnds.Insert(file.Text, raw, cancellationToken);
        return new LexedFile(file, withStatementEnds, scanner.Diagnostics);
    }

    public static LexedFile LexWithoutStatementEnds(SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var scanner = new TokenScanner(file);
        List<Token> raw = scanner.Scan();
        return new LexedFile(file, raw, scanner.Diagnostics);
    }
}
