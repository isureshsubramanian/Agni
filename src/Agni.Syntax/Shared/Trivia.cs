using Agni.Diagnostics;

namespace Agni.Syntax;

public enum TriviaKind
{
    None = 0,
    Whitespace,
    Comment,
    LineBreak,
    ByteOrderMark,
}

public readonly record struct TriviaPiece(TriviaKind Kind, TextSpan Span);

public static class Trivia
{
    public static IReadOnlyList<TriviaPiece> Split(string text, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (span.End > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(span), $"Span {span} is past the end of the text.");
        }

        var pieces = new List<TriviaPiece>();
        int i = span.Start;
        while (i < span.End)
        {
            int start = i;
            char c = text[i];
            TriviaKind kind;
            if (c == ' ' || c == '\t')
            {
                while (i < span.End && (text[i] == ' ' || text[i] == '\t'))
                {
                    i++;
                }

                kind = TriviaKind.Whitespace;
            }
            else if (c == '\r')
            {
                i += i + 1 < span.End && text[i + 1] == '\n' ? 2 : 1;
                kind = TriviaKind.LineBreak;
            }
            else if (c == '\n')
            {
                i++;
                kind = TriviaKind.LineBreak;
            }
            else if (c == '/' && i + 1 < span.End && text[i + 1] == '/')
            {
                while (i < span.End && text[i] != '\n' && text[i] != '\r')
                {
                    i++;
                }

                kind = TriviaKind.Comment;
            }
            else if (c == '\uFEFF')
            {
                i++;
                kind = TriviaKind.ByteOrderMark;
            }
            else
            {
                throw new ArgumentException($"Offset {i} holds '{c}', which is not trivia.", nameof(span));
            }

            pieces.Add(new TriviaPiece(kind, TextSpan.FromBounds(start, i)));
        }

        return pieces;
    }
}
