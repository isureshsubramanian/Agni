using Agni.Diagnostics;

namespace Agni.Syntax;

internal static class FormatCheck
{
    public static bool SameTokens(string before, string after) => Significant(before).SequenceEqual(Significant(after));

    public static List<(TokenKind Kind, string Text)> Significant(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var file = new SourceFile("check.agni", text);
        LexedFile lexed = Lexer.LexWithoutStatementEnds(file);
        var kept = new List<(TokenKind Kind, string Text)>();
        foreach (Token token in lexed.Tokens)
        {
            if (token.Kind == TokenKind.EndOfFile)
            {
                continue;
            }

            if (token.Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.Greater && kept.Count > 0 && kept[^1].Kind == TokenKind.Comma)
            {
                kept.RemoveAt(kept.Count - 1);
            }

            if (token.Kind == TokenKind.GreaterGreater)
            {
                kept.Add((TokenKind.Greater, ">"));
                kept.Add((TokenKind.Greater, ">"));
                continue;
            }

            kept.Add((token.Kind, lexed.TextOf(token)));
        }

        return kept;
    }
}
