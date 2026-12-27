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
        var open = new Stack<bool>();
        var parallelGroups = new Stack<bool>();
        foreach (Token token in lexed.Tokens)
        {
            if (token.Kind == TokenKind.EndOfFile)
            {
                continue;
            }

            if (token.Kind == TokenKind.Comma && open.Count > 0 && open.Peek())
            {
                continue;
            }

            bool closesParallelGroup = false;
            if (token.Kind is TokenKind.OpenBrace or TokenKind.OpenParen or TokenKind.OpenBracket)
            {
                open.Push(token.Kind == TokenKind.OpenBrace && OpensDataBody(kept));
                parallelGroups.Push(token.Kind == TokenKind.OpenBrace && kept.Count > 0 && kept[^1].Kind == TokenKind.ParallelKeyword);
            }
            else if (token.Kind is TokenKind.CloseBrace or TokenKind.CloseParen or TokenKind.CloseBracket && open.Count > 0)
            {
                open.Pop();
                closesParallelGroup = parallelGroups.Pop() && token.Kind == TokenKind.CloseBrace;
            }

            if ((closesParallelGroup || token.Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.Greater or TokenKind.GreaterGreater) && kept.Count > 0 && kept[^1].Kind == TokenKind.Comma)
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

    private static bool OpensDataBody(List<(TokenKind Kind, string Text)> kept)
    {
        for (int i = kept.Count - 1; i >= 0; i--)
        {
            switch (kept[i].Kind)
            {
                case TokenKind.RecordKeyword:
                case TokenKind.ChoiceKeyword:
                    return true;
                case TokenKind.TypeName:
                case TokenKind.Name:
                case TokenKind.Less:
                case TokenKind.Greater:
                case TokenKind.Comma:
                case TokenKind.Colon:
                case TokenKind.Dot:
                    continue;
                default:
                    return false;
            }
        }

        return false;
    }
}
