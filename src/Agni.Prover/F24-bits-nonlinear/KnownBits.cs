using System.Numerics;

namespace Agni.Prover;

internal readonly record struct Interval(BigInteger Low, BigInteger High)
{
    public bool NonNegative => Low.Sign >= 0;

    public Interval Meet(Interval other) => new(BigInteger.Max(Low, other.Low), BigInteger.Min(High, other.High));
}

internal static class KnownBits
{
    public const string And = "band";

    public const string Or = "bor";

    public const string Xor = "bxor";

    public const string Left = "shl";

    public const string Right = "shr";

    public const int LastCount = 63;

    public const int MostWidth = 64;

    private const int MaxBits = 13_000;

    private static readonly BigInteger Word = BigInteger.One << 64;

    private static readonly BigInteger Half = BigInteger.One << 63;

    private static readonly BigInteger Huge = BigInteger.One << MaxBits;

    public static bool IsBitHead(string head) => head is And or Or or Xor or Left or Right;

    public static bool IsBitTerm(Term term) => term.Kind == TermKind.Apply && term.Args.Count == 2 && IsBitHead(term.Head);

    public static BigInteger Power(int k) => BigInteger.One << k;

    public static Interval? Of(Term term, Func<Term, Interval?> atom)
    {
        Interval? own = term.IsNumber ? new Interval(term.Value, term.Value) : null;
        Interval? computed = own ?? term.Kind switch
        {
            TermKind.Add or TermKind.Subtract or TermKind.Multiply => Arithmetic(term, atom),
            TermKind.Apply when IsBitTerm(term) => Bits(term, atom),
            _ => null,
        };
        if (term.IsNumber || term.Kind is TermKind.Add or TermKind.Subtract or TermKind.Multiply)
        {
            return computed;
        }

        Interval? known = atom(term);
        return (computed, known) switch
        {
            ({ } c, { } k) => c.Meet(k),
            ({ } c, null) => c,
            _ => known,
        };
    }

    public static int? Width(Interval interval)
    {
        if (!interval.NonNegative)
        {
            return null;
        }

        int width = Math.Max(1, (int)interval.High.GetBitLength());
        return width <= MostWidth ? width : null;
    }

    public static (int Low, int High)? Run(BigInteger mask)
    {
        if (mask.Sign < 0)
        {
            BigInteger low = -mask;
            return low.IsPowerOfTwo && low >= 2 && low <= Power(LastCount) ? ((int)low.GetBitLength() - 1, MostWidth) : null;
        }

        if (mask.IsZero)
        {
            return null;
        }

        int j = 0;
        BigInteger shifted = mask;
        while (shifted.IsEven)
        {
            shifted >>= 1;
            j++;
        }

        if (!(shifted + 1).IsPowerOfTwo)
        {
            return null;
        }

        int k = j + (int)shifted.GetBitLength();
        return k <= LastCount ? (j, k) : null;
    }

    public static BigInteger? Value(Term term, IReadOnlyDictionary<string, BigInteger> values)
    {
        BigInteger? v = term.Kind switch
        {
            TermKind.Number => term.Value,
            TermKind.Name => values.TryGetValue(term.Head, out BigInteger given) ? given : null,
            TermKind.Apply when IsBitTerm(term) => Pair(term, values) is var (a, b) ? Bit(term.Head, a, b) : null,
            TermKind.Add or TermKind.Subtract or TermKind.Multiply or TermKind.Divide or TermKind.Remainder => Pair(term, values) is var (a, b) ? Plain(term.Kind, a, b) : null,
            _ => null,
        };
        return v is { } found && BigInteger.Abs(found) < Huge ? found : null;
    }

    public static bool? Truth(Formula formula, IReadOnlyDictionary<string, BigInteger> values)
    {
        switch (formula.Kind)
        {
            case FormulaKind.True:
                return true;
            case FormulaKind.False:
                return false;
            case FormulaKind.Not:
                return !Truth(formula.A, values);
            case FormulaKind.And or FormulaKind.Or or FormulaKind.Implies:
            {
                bool? a = Truth(formula.A, values);
                bool? b = Truth(formula.B, values);
                if (a is not { } x || b is not { } y)
                {
                    return null;
                }

                return formula.Kind == FormulaKind.And ? x && y : formula.Kind == FormulaKind.Or ? x || y : !x || y;
            }

            case FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below:
            {
                if (Value(formula.Left, values) is not { } a || Value(formula.Right, values) is not { } b)
                {
                    return null;
                }

                return formula.Kind == FormulaKind.Equal ? a == b : formula.Kind == FormulaKind.AtMost ? a <= b : a < b;
            }

            default:
                return null;
        }
    }

    public static bool Evaluable(Formula formula) => formula.Kind switch
    {
        FormulaKind.True or FormulaKind.False => true,
        FormulaKind.Not or FormulaKind.And or FormulaKind.Or or FormulaKind.Implies => formula.Parts.All(Evaluable),
        FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below => formula.Terms.All(Evaluable),
        _ => false,
    };

    public static bool Evaluable(Term term) => term.Kind switch
    {
        TermKind.Number or TermKind.Name => true,
        TermKind.Apply => IsBitTerm(term) && term.Args.All(Evaluable),
        _ => term.Args.All(Evaluable),
    };

    public static long Nodes(Formula formula) => 1 + formula.Parts.Sum(Nodes) + formula.Terms.Sum(Nodes);

    public static long Nodes(Term term) => 1 + term.Args.Sum(Nodes);

    private static (BigInteger A, BigInteger B)? Pair(Term term, IReadOnlyDictionary<string, BigInteger> values) =>
        Value(term.Args[0], values) is { } a && Value(term.Args[1], values) is { } b ? (a, b) : null;

    private static BigInteger? Plain(TermKind kind, BigInteger a, BigInteger b) => kind switch
    {
        TermKind.Add => a + b,
        TermKind.Subtract => a - b,
        TermKind.Multiply => a * b,
        _ when b.IsZero => null,
        TermKind.Divide => BigInteger.Divide(a, b),
        _ => BigInteger.Remainder(a, b),
    };

    internal static BigInteger? Bit(string head, BigInteger a, BigInteger b)
    {
        switch (head)
        {
            case And:
                return a & b;
            case Or:
                return a | b;
            case Xor:
                return a ^ b;
            default:
                if (b.Sign < 0 || b > LastCount)
                {
                    return null;
                }

                int k = (int)b;
                if (head == Right)
                {
                    return a >> k;
                }

                BigInteger w = (a << k) & (Word - 1);
                return w >= Half ? w - Word : w;
        }
    }

    private static Interval? Arithmetic(Term term, Func<Term, Interval?> atom)
    {
        if (Of(term.Args[0], atom) is not { } a || Of(term.Args[1], atom) is not { } b)
        {
            return null;
        }

        return term.Kind switch
        {
            TermKind.Add => new Interval(a.Low + b.Low, a.High + b.High),
            TermKind.Subtract => new Interval(a.Low - b.High, a.High - b.Low),
            _ => Corners(a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High),
        };
    }

    private static Interval? Bits(Term term, Func<Term, Interval?> atom)
    {
        Interval? a = Of(term.Args[0], atom);
        Interval? b = Of(term.Args[1], atom);
        switch (term.Head)
        {
            case And:
                if (a is { NonNegative: true } x && b is { NonNegative: true } y)
                {
                    return new Interval(BigInteger.Zero, BigInteger.Min(x.High, y.High));
                }

                return a is { NonNegative: true } p ? new Interval(BigInteger.Zero, p.High)
                    : b is { NonNegative: true } q ? new Interval(BigInteger.Zero, q.High)
                    : null;
            case Or or Xor:
                if (a is not { NonNegative: true } l || b is not { NonNegative: true } r || Width(new Interval(BigInteger.Zero, BigInteger.Max(l.High, r.High))) is not { } w)
                {
                    return null;
                }

                return new Interval(term.Head == Or ? BigInteger.Max(l.Low, r.Low) : BigInteger.Zero, Power(w) - 1);
            default:
                return Shift(term.Head == Left, a, b);
        }
    }

    private static Interval? Shift(bool left, Interval? value, Interval? count)
    {
        if (value is not { } a || count is not { } n || n.Low.Sign < 0 || n.High > LastCount)
        {
            return null;
        }

        int low = (int)n.Low;
        int high = (int)n.High;
        if (!left)
        {
            return Corners(a.Low >> low, a.Low >> high, a.High >> low, a.High >> high);
        }

        Interval corners = Corners(a.Low << low, a.Low << high, a.High << low, a.High << high);
        return corners.Low >= -Half && corners.High < Half ? corners : null;
    }

    private static Interval Corners(params ReadOnlySpan<BigInteger> values)
    {
        BigInteger low = values[0];
        BigInteger high = values[0];
        foreach (BigInteger value in values)
        {
            low = BigInteger.Min(low, value);
            high = BigInteger.Max(high, value);
        }

        return new Interval(low, high);
    }
}
