using Agni.Diagnostics;

namespace Agni.Syntax;

public static class StatementEnds
{
    private enum Opener
    {
        Paren,
        Bracket,
        Brace,
        TextHole,
    }

    public static List<Token> Insert(string text, IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        var result = new List<Token>(tokens.Count + (tokens.Count / 4) + 1);
        var open = new Stack<Opener>();
        var openCounts = new int[4];
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Kind == TokenKind.EndOfFile)
            {
                if (result.Count > 0 && result[^1].Kind != TokenKind.NewLine)
                {
                    result.Add(Synthetic(token.Span.Start));
                }

                result.Add(token);
                continue;
            }

            result.Add(token);
            Track(token.Kind, open, openCounts);
            if (!token.EndsLine)
            {
                continue;
            }

            if (openCounts[(int)Opener.TextHole] > 0)
            {
                CloseTextHoles(open, openCounts);
            }

            if (EndsStatement(tokens, i, open))
            {
                bool tentative = token.Kind is TokenKind.Greater or TokenKind.GreaterGreater;
                result.Add(Synthetic(LineBreakStart(text, token.FullSpan.End), tentative));
            }
        }

        return result;
    }

    private static bool EndsStatement(IReadOnlyList<Token> tokens, int index, Stack<Opener> open)
    {
        if (open.Count > 0 && open.Peek() is Opener.Paren or Opener.Bracket)
        {
            return false;
        }

        if (TokenFacts.ContinuesLineAfter(tokens[index].Kind))
        {
            return false;
        }

        if (index + 1 < tokens.Count && TokenFacts.ContinuesLineBefore(tokens[index + 1].Kind))
        {
            bool startsElseArm = tokens[index + 1].Kind == TokenKind.ElseKeyword
                && index + 2 < tokens.Count
                && tokens[index + 2].Kind == TokenKind.FatArrow;
            return startsElseArm;
        }

        return true;
    }

    private static void Track(TokenKind kind, Stack<Opener> open, int[] openCounts)
    {
        switch (kind)
        {
            case TokenKind.OpenParen:
                Push(Opener.Paren, open, openCounts);
                break;
            case TokenKind.OpenBracket:
                Push(Opener.Bracket, open, openCounts);
                break;
            case TokenKind.OpenBrace:
                Push(Opener.Brace, open, openCounts);
                break;
            case TokenKind.CloseParen:
                PopThrough(Opener.Paren, open, openCounts);
                break;
            case TokenKind.CloseBracket:
                PopThrough(Opener.Bracket, open, openCounts);
                break;
            case TokenKind.CloseBrace:
                PopThrough(Opener.Brace, open, openCounts);
                break;
            case TokenKind.TextStart:
                Push(Opener.TextHole, open, openCounts);
                break;
            case TokenKind.TextMiddle:
                PopThrough(Opener.TextHole, open, openCounts);
                Push(Opener.TextHole, open, openCounts);
                break;
            case TokenKind.TextEnd:
                PopThrough(Opener.TextHole, open, openCounts);
                break;
            default:
                break;
        }
    }

    private static void Push(Opener opener, Stack<Opener> open, int[] openCounts)
    {
        open.Push(opener);
        openCounts[(int)opener]++;
    }

    private static void PopThrough(Opener opener, Stack<Opener> open, int[] openCounts)
    {
        if (openCounts[(int)opener] == 0)
        {
            return;
        }

        while (open.Count > 0)
        {
            Opener popped = open.Pop();
            openCounts[(int)popped]--;
            if (popped == opener)
            {
                return;
            }
        }
    }

    private static void CloseTextHoles(Stack<Opener> open, int[] openCounts)
    {
        while (openCounts[(int)Opener.TextHole] > 0 && open.Count > 0)
        {
            Opener popped = open.Pop();
            openCounts[(int)popped]--;
        }
    }

    private static int LineBreakStart(string text, int fullEnd)
    {
        if (fullEnd >= 1 && text[fullEnd - 1] == '\n')
        {
            return fullEnd >= 2 && text[fullEnd - 2] == '\r' ? fullEnd - 2 : fullEnd - 1;
        }

        return fullEnd >= 1 && text[fullEnd - 1] == '\r' ? fullEnd - 1 : fullEnd;
    }

    private static Token Synthetic(int position, bool tentative = false) =>
        new(
            TokenKind.NewLine,
            new TextSpan(position, 0),
            new TextSpan(position, 0),
            tentative ? TokenMarks.Tentative : TokenMarks.None);
}
