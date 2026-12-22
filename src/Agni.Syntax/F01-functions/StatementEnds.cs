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

    public static List<Token> Insert(string text, IReadOnlyList<Token> tokens) => Insert(text, tokens, CancellationToken.None);

    internal static List<Token> Insert(string text, IReadOnlyList<Token> tokens, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        var result = new List<Token>(tokens.Count + (tokens.Count / 4) + 1);
        var state = new BracketState();
        for (int i = 0; i < tokens.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Step(text, tokens, i, state, result);
        }

        return result;
    }

    internal sealed class Feeder
    {
        private readonly string _text;
        private readonly IReadOnlyList<Token> _raw;
        private readonly BracketState _state = new();

        public Feeder(string text, IReadOnlyList<Token> raw)
        {
            _text = text;
            _raw = raw;
        }

        public int Next { get; private set; }

        public bool Done => Next >= _raw.Count;

        public Token Raw(int index) => _raw[index];

        public void FeedOne(List<Token> into, List<int> rawIndexes)
        {
            int before = into.Count;
            int index = Next;
            Next++;
            Step(_text, _raw, index, _state, into);
            for (int i = before; i < into.Count; i++)
            {
                rawIndexes.Add(into[i].Kind == TokenKind.NewLine ? -1 : index);
            }
        }

        public void Restart(int rawIndex, Token? previous, List<Token> into, List<int> rawIndexes)
        {
            Next = rawIndex;
            _state.Open.Clear();
            Array.Clear(_state.Counts);
            if (previous is { EndsLine: true } before && rawIndex < _raw.Count && !TokenFacts.ContinuesLineBefore(_raw[rawIndex].Kind))
            {
                into.Add(Synthetic(LineBreakStart(_text, before.FullSpan.End)));
                rawIndexes.Add(-1);
            }
        }
    }

    private static void Step(string text, IReadOnlyList<Token> tokens, int i, BracketState state, List<Token> result)
    {
        Token token = tokens[i];
        if (token.Kind == TokenKind.EndOfFile)
        {
            if (result.Count > 0 && result[^1].Kind != TokenKind.NewLine)
            {
                result.Add(Synthetic(token.Span.Start));
            }

            result.Add(token);
            return;
        }

        result.Add(token);
        Track(token.Kind, state.Open, state.Counts);
        if (!token.EndsLine)
        {
            return;
        }

        if (state.Counts[(int)Opener.TextHole] > 0)
        {
            CloseTextHoles(state.Open, state.Counts);
        }

        if (StartsDeclarationAtLineStart(text, tokens, i + 1))
        {
            state.Open.Clear();
            Array.Clear(state.Counts);
        }

        if (EndsStatement(tokens, i, state.Open))
        {
            bool tentative = token.Kind is TokenKind.Greater or TokenKind.GreaterGreater;
            result.Add(Synthetic(LineBreakStart(text, token.FullSpan.End), tentative));
        }
    }

    private static bool StartsDeclarationAtLineStart(string text, IReadOnlyList<Token> tokens, int index)
    {
        if (index >= tokens.Count)
        {
            return false;
        }

        Token token = tokens[index];
        bool declaration = token.Kind switch
        {
            TokenKind.FnKeyword => index + 1 >= tokens.Count || tokens[index + 1].Kind != TokenKind.OpenParen,
            TokenKind.PubKeyword or TokenKind.TestKeyword or TokenKind.AsyncKeyword
                or TokenKind.RecordKeyword or TokenKind.ChoiceKeyword or TokenKind.InterfaceKeyword or TokenKind.TypeKeyword
                or TokenKind.KeeperKeyword or TokenKind.ForeignKeyword or TokenKind.LemmaKeyword
                or TokenKind.UseKeyword or TokenKind.RefinesKeyword => true,
            TokenKind.MutKeyword => index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.FnKeyword,
            _ => false,
        };
        int start = token.Span.Start;
        return declaration && start > 0 && start <= text.Length && text[start - 1] is '\n' or '\r';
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

    private sealed class BracketState
    {
        public Stack<Opener> Open { get; } = new();

        public int[] Counts { get; } = new int[4];
    }

    private static Token Synthetic(int position, bool tentative = false) =>
        new(
            TokenKind.NewLine,
            new TextSpan(position, 0),
            new TextSpan(position, 0),
            tentative ? TokenMarks.Tentative : TokenMarks.None);
}
