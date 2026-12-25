using Agni.Diagnostics;

namespace Agni.Syntax;

[Flags]
public enum TokenMarks
{
    None = 0,
    Malformed = 1,
    EndsLine = 2,
    Tentative = 4,
    WebAddress = 8,
}

public readonly record struct Token
{
    public Token(
        TokenKind kind,
        TextSpan span,
        TextSpan fullSpan,
        TokenMarks marks = TokenMarks.None,
        ulong integerValue = 0,
        double floatValue = 0,
        string? textValue = null)
    {
        if (fullSpan.Start > span.Start || fullSpan.End < span.End)
        {
            throw new ArgumentOutOfRangeException(nameof(fullSpan), $"The full span {fullSpan} must contain the span {span}.");
        }

        Kind = kind;
        Span = span;
        FullSpan = fullSpan;
        Marks = marks;
        IntegerValue = integerValue;
        FloatValue = floatValue;
        TextValue = textValue;
    }

    public TokenKind Kind { get; }

    public TextSpan Span { get; }

    public TextSpan FullSpan { get; }

    public TokenMarks Marks { get; }

    public ulong IntegerValue { get; }

    public double FloatValue { get; }

    public string? TextValue { get; }

    public TextSpan LeadingTriviaSpan => TextSpan.FromBounds(FullSpan.Start, Span.Start);

    public TextSpan TrailingTriviaSpan => TextSpan.FromBounds(Span.End, FullSpan.End);

    public bool IsMalformed => (Marks & TokenMarks.Malformed) != 0;

    public bool EndsLine => (Marks & TokenMarks.EndsLine) != 0;

    public bool IsTentative => (Marks & TokenMarks.Tentative) != 0;

    public bool IsWebAddress => (Marks & TokenMarks.WebAddress) != 0;

    public bool IsSynthetic => Kind == TokenKind.NewLine;

    public Token WithMarks(TokenMarks marks) => new(Kind, Span, FullSpan, marks, IntegerValue, FloatValue, TextValue);

    public Token WithFullEnd(int fullEnd) =>
        new(Kind, Span, TextSpan.FromBounds(FullSpan.Start, fullEnd), Marks, IntegerValue, FloatValue, TextValue);

    public override string ToString() => $"{Kind} {Span}";
}
