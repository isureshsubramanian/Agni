using System.Numerics;
using System.Text;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed class TextSym : Sym
{
    public TextSym(Term code)
    {
        Code = code;
    }

    public Term Code { get; }

    public string? Literal { get; init; }

    public List<TextEquality>? InputEqualities { get; set; }

    public override string Key => "text " + Code.Text;
}

public static class TextHeads
{
    public const string Length = "tlen";

    public const string At = "tat";

    public const string Join = "tcat";

    public const string Part = "tsub";

    public const string One = "tone";

    public const string Compare = "tcmp";

    public static bool IsTextHead(string head) => head is Length or At or Join or Part or One or Compare;

    public static bool IsTextTerm(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term.Kind == TermKind.Apply && IsTextHead(term.Head);
    }

    public static Term LengthOf(Term text) => Term.Apply(Length, [text]);

    public static Term Joined(Term first, Term second) => Term.Apply(Join, [first, second]);

    public static Term PartOf(Term text, Term from, Term to) => Term.Apply(Part, [text, from, to]);

    public static Term Character(int codePoint) => Term.Apply(One, [Term.Number(codePoint)]);

    public static Term Compared(Term first, Term second) => Term.Apply(Compare, [first, second]);

    public static IReadOnlyList<int> CodePoints(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var points = new List<int>(text.Length);
        int at = 0;
        while (at < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(at), out Rune rune, out int used) == System.Buffers.OperationStatus.Done)
            {
                points.Add(rune.Value);
                at += used;
            }
            else
            {
                points.Add(text[at]);
                at++;
            }
        }

        return points;
    }

    public static Term Tree(IReadOnlyList<int> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Count == 0 ? Term.Number(BigInteger.Zero) : Tree(points, 0, points.Count);
    }

    public static int Depth(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term.Args.Count == 0 ? 1 : 1 + term.Args.Max(Depth);
    }

    private static Term Tree(IReadOnlyList<int> points, int from, int to)
    {
        if (to - from == 1)
        {
            return Character(points[from]);
        }

        int middle = from + ((to - from) / 2);
        return Joined(Tree(points, from, middle), Tree(points, middle, to));
    }
}

internal sealed partial class Walker
{
    private readonly Dictionary<string, Term> longTexts = new(StringComparer.Ordinal);

    public static readonly BigInteger LongestText = int.MaxValue;

    private TextSym FreshText(string hint, PathState path)
    {
        Term code = Term.Name(names.Fresh(hint));
        path.Assume(Formula.AtMost(Zero, code));
        path.Assume(NotTooLong(code));
        return new TextSym(code);
    }

    private TextSym MadeText(string hint, PathState path)
    {
        Term code = Term.Name(names.Fresh(hint));
        path.Assume(Formula.Below(Zero, code));
        path.Assume(NotTooLong(code));
        return new TextSym(code);
    }

    private static Formula NotTooLong(Term code) => Formula.AtMost(TextHeads.LengthOf(code), Term.Number(LongestText));

    private static TextSym TextItem(Term item, PathState path)
    {
        path.Assume(Formula.AtMost(Zero, item));
        path.Assume(NotTooLong(item));
        return new TextSym(item);
    }

    private TextSym WrittenText(string text, PathState path)
    {
        if (text.Length <= MaxTermText)
        {
            Term tree = TextHeads.Tree(TextHeads.CodePoints(text));
            if (tree.Text.Length <= MaxTermText)
            {
                return new TextSym(tree) { Literal = text };
            }
        }

        if (!longTexts.TryGetValue(text, out Term? named))
        {
            named = Term.Name(names.Fresh("long_text"));
            longTexts.Add(text, named);
        }

        path.Note(Limits.DecimalsAndText);
        path.Assume(Formula.Below(Zero, named));
        return new TextSym(named) { Literal = text };
    }

    private TextSym TextValue(CorePrimitive primitive, List<Sym> values, PathState path)
    {
        if (primitive.Operation == CoreOperation.TextOf && values is [IntSym or FloatSym])
        {
            path.Note(Limits.TextOfNumber);
        }

        path.Note(Limits.DecimalsAndText);
        switch (primitive.Operation)
        {
            case CoreOperation.Concat when values.Count > 0 && values.All(static v => v is TextSym):
            {
                Term joined = ((TextSym)values[0]).Code;
                for (int i = 1; i < values.Count; i++)
                {
                    joined = TextHeads.Joined(joined, ((TextSym)values[i]).Code);
                }

                return new TextSym(joined);
            }

            case CoreOperation.TextOf or CoreOperation.QuoteText:
                return MadeText("shown", path);
            default:
                return FreshText("text", path);
        }
    }

    private Formula SameText(TextSym left, TextSym right, PathState path)
    {
        if (left.Code.Equals(right.Code))
        {
            return Formula.True;
        }

        path.Note(Limits.DecimalsAndText);
        Formula equal = Formula.Equal(left.Code, right.Code);
        (List<TextEquality>? equalities, string? literal) = (left, right) switch
        {
            ({ InputEqualities: { } found }, { Literal: { } written }) => (found, written),
            ({ Literal: { } written }, { InputEqualities: { } found }) => (found, written),
            _ => (null, null),
        };
        if (equalities is null || literal is null)
        {
            return equal;
        }

        string fact = names.Fresh("p_same");
        equalities.Add(new TextEquality(fact, literal));
        Formula named = Formula.Name(fact);
        path.Assume(Formula.Same(named, equal));
        return named;
    }

    private TextSym MergeText(Formula condition, TextSym whenTrue, TextSym whenFalse, PathState path)
    {
        if (whenTrue.Code.Equals(whenFalse.Code))
        {
            return whenTrue;
        }

        Term merged = Term.Name(names.Fresh("pick_text"));
        path.Assume(Formula.IfThen(condition, Formula.Equal(merged, whenTrue.Code)));
        path.Assume(Formula.IfThen(Formula.Negate(condition), Formula.Equal(merged, whenFalse.Code)));
        return new TextSym(merged);
    }

    private static string? TextLimit(Term part) => TextHeads.IsTextTerm(part) ? Limits.DecimalsAndText : null;
}
