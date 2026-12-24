using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed class FloatSym : Sym
{
    public FloatSym(Term pattern)
    {
        Pattern = pattern;
    }

    public Term Pattern { get; }

    public override string Key => "f" + Pattern.Text;
}

internal static class FloatTerms
{
    public const string AddHead = "fadd";

    public const string SubtractHead = "fsub";

    public const string MultiplyHead = "fmul";

    public const string DivideHead = "fdiv";

    public const string RemainderHead = "frem";

    public const string FromIntHead = "ffrom";

    public const string ToIntHead = "fto";

    public const string ValueHead = "fval";

    public static readonly BigInteger Unit = BigInteger.One << 1074;

    public static readonly BigInteger InfinityValue = BigInteger.One << 2098;

    public static readonly BigInteger SignBit = long.MinValue;

    private static readonly BigInteger LowestNaNAbove = 9218868437227405313;

    private static readonly BigInteger HighestFinite = 9218868437227405311;

    private static readonly BigInteger LowestNaNBelow = -4503599627370495;

    private static readonly BigInteger MostNegativeFinite = -4503599627370497;

    private static readonly BigInteger RoundLow = -((BigInteger.One << 64) + 1) * Unit;

    private static readonly BigInteger RoundHigh = ((BigInteger.One << 64) - 1) * Unit;

    public static bool IsHead(string head) =>
        head is AddHead or SubtractHead or MultiplyHead or DivideHead or RemainderHead or FromIntHead or ToIntHead or ValueHead;

    public static Term Literal(double value) => Term.Number(BitConverter.DoubleToInt64Bits(value));

    public static Formula InRange(Term v) =>
        v.IsNumber ? Fixed(v.Value >= Ranges.Smallest && v.Value <= Ranges.Largest) : Ranges.Int(v);

    public static Formula IsNaN(Term v) =>
        v.IsNumber && Pattern(v) is long bits
            ? Fixed(double.IsNaN(BitConverter.Int64BitsToDouble(bits)))
            : Formula.Or(Within(LowestNaNAbove, v, Ranges.Largest), Within(LowestNaNBelow, v, BigInteger.MinusOne));

    public static Formula NotNaN(Term v) => Formula.Negate(IsNaN(v));

    public static Formula IsFinite(Term v) =>
        v.IsNumber && Pattern(v) is long bits
            ? Fixed(double.IsFinite(BitConverter.Int64BitsToDouble(bits)))
            : Formula.Or(Within(BigInteger.Zero, v, HighestFinite), Within(Ranges.Smallest, v, MostNegativeFinite));

    public static Term ValueOf(Term v) =>
        v.IsNumber && Pattern(v) is long bits ? Term.Number(Units(bits)) : Term.Apply(ValueHead, [v]);

    public static Term Negated(Term v) =>
        v.IsNumber && Pattern(v) is long bits
            ? Term.Number(bits ^ long.MinValue)
            : Term.Apply(Walker.XorHead, [v, Term.Number(SignBit)]);

    public static Formula Compare(CoreOperation operation, Term left, Term right)
    {
        Term a = ValueOf(left);
        Term b = ValueOf(right);
        Formula order = operation switch
        {
            CoreOperation.Less => Below(a, b),
            CoreOperation.LessEqual => AtMost(a, b),
            CoreOperation.Greater => Below(b, a),
            CoreOperation.GreaterEqual => AtMost(b, a),
            _ => Equal(a, b),
        };
        return Formula.AllOf([NotNaN(left), NotNaN(right), order]);
    }

    public static Formula SameAnswer(Term left, Term right) =>
        left.Equals(right) ? Formula.True
            : Formula.Either(Equal(left, right), Formula.Both(IsNaN(left), IsNaN(right)));

    public static Formula RoundFits(Term v)
    {
        Term twice = Term.Multiply(Term.Number(2), ValueOf(v));
        return Formula.AllOf([IsFinite(v), Below(Term.Number(RoundLow), twice), Below(twice, Term.Number(RoundHigh))]);
    }

    public static BigInteger Units(long bits)
    {
        double value = BitConverter.Int64BitsToDouble(bits);
        if (double.IsNaN(value))
        {
            return BigInteger.Zero;
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? InfinityValue : -InfinityValue;
        }

        ulong raw = unchecked((ulong)bits);
        int exponent = (int)((raw >> 52) & 0x7FF);
        BigInteger fraction = raw & ((1UL << 52) - 1);
        BigInteger magnitude = exponent == 0 ? fraction : ((BigInteger.One << 52) + fraction) << (exponent - 1);
        return (raw >> 63) == 1 ? -magnitude : magnitude;
    }

    private static long? Pattern(Term v) =>
        v.Value >= Ranges.Smallest && v.Value <= Ranges.Largest ? (long)v.Value : null;

    private static Formula Fixed(bool value) => value ? Formula.True : Formula.False;

    private static Formula Within(BigInteger low, Term v, BigInteger high) =>
        Formula.And(Formula.AtMost(Term.Number(low), v), Formula.AtMost(v, Term.Number(high)));

    private static Formula Below(Term a, Term b) =>
        a.IsNumber && b.IsNumber ? Fixed(a.Value < b.Value) : Formula.Below(a, b);

    private static Formula AtMost(Term a, Term b) =>
        a.IsNumber && b.IsNumber ? Fixed(a.Value <= b.Value) : Formula.AtMost(a, b);

    private static Formula Equal(Term a, Term b) =>
        a.IsNumber && b.IsNumber ? Fixed(a.Value == b.Value) : Formula.Equal(a, b);
}

internal sealed partial class Walker
{
    private readonly Dictionary<string, string> floatLimits = new(StringComparer.Ordinal);

    private static bool HoldsItemTerms(ListSym list) => list.HasCodes || list.Element.Kind == CoreTypeKind.FloatType;

    private FloatSym FreshFloat(string hint, PathState path)
    {
        Term term = Term.Name(names.Fresh(hint));
        path.Assume(FloatTerms.InRange(term));
        return new FloatSym(term);
    }

    private static FloatSym FloatItem(Term item, PathState path)
    {
        path.Assume(FloatTerms.InRange(item));
        return new FloatSym(item);
    }

    private Sym Floats(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        if (values.Any(static v => v is not FloatSym) && primitive.Operation != CoreOperation.IntToFloat)
        {
            return Limited(Limits.Unknown, primitive.Type, "value", path);
        }

        switch (primitive.Operation)
        {
            case CoreOperation.AddFloat or CoreOperation.SubtractFloat or CoreOperation.MultiplyFloat or CoreOperation.DivideFloat or CoreOperation.RemainderFloat:
            {
                string head = primitive.Operation switch
                {
                    CoreOperation.AddFloat => FloatTerms.AddHead,
                    CoreOperation.SubtractFloat => FloatTerms.SubtractHead,
                    CoreOperation.MultiplyFloat => FloatTerms.MultiplyHead,
                    CoreOperation.DivideFloat => FloatTerms.DivideHead,
                    _ => FloatTerms.RemainderHead,
                };
                string limit = primitive.Operation == CoreOperation.RemainderFloat ? Limits.FloatRemainder : Limits.FloatRounding;
                return FloatResult(Term.Apply(head, [((FloatSym)values[0]).Pattern, ((FloatSym)values[1]).Pattern]), limit, path);
            }

            case CoreOperation.NegateFloat:
            {
                Term negated = FloatTerms.Negated(((FloatSym)values[0]).Pattern);
                return negated.IsNumber ? new FloatSym(negated) : FloatResult(negated, Limits.FloatNegation, path);
            }

            case CoreOperation.IntToFloat:
                return values[0] is IntSym whole
                    ? FloatResult(Term.Apply(FloatTerms.FromIntHead, [whole.Term]), Limits.FloatRounding, path)
                    : Limited(Limits.Unknown, primitive.Type, "value", path);
            default:
                return RoundToInt(primitive, ((FloatSym)values[0]).Pattern, path, promise);
        }
    }

    private FloatSym FloatResult(Term term, string limit, PathState path)
    {
        path.Note(limit);
        if (term.Text.Length > MaxTermText)
        {
            path.Note(Limits.TooLarge);
            FloatSym large = FreshFloat("large", path);
            names.Limited.TryAdd(large.Pattern.Text, Limits.TooLarge);
            return large;
        }

        floatLimits.TryAdd(term.Text, limit);
        return new FloatSym(term);
    }

    private IntSym RoundToInt(CorePrimitive primitive, Term pattern, PathState path, bool promise)
    {
        Formula fits = FloatTerms.RoundFits(pattern);
        if (!promise)
        {
            if (!Proving(path))
            {
                string limit = LimitOf([pattern], path, division: false) ?? Limits.FloatRoundFits;
                Found.Add(new Obligation(function.Name, ObligationKind.RoundFits, null, primitive, primitive.Span, fits, path.Facts, limit));
                path.Assume(fits);
            }
        }
        else if (checking is { } site && !Proving(path))
        {
            var obligation = new Obligation(
                function.Name,
                site.Kind,
                site.Helper,
                null,
                site.Span,
                fits,
                path.Facts,
                site.Check is null ? Limits.InvariantArithmetic : Limits.PromiseArithmetic)
            {
                Check = site.Check,
            };
            Found.Add(site.Check is not null && lineFacts is not null ? Leaning(obligation, path) : obligation);
            int before = path.Facts.Count;
            path.Assume(fits);
            if (site.Check is not null && lineFacts is not null && path.Facts.Count > before)
            {
                lineFacts.Add(path.Facts[^1]);
            }
        }

        Term whole = Term.Apply(FloatTerms.ToIntHead, [pattern]);
        path.Note(Limits.FloatRoundValue);
        floatLimits.TryAdd(whole.Text, Limits.FloatRoundValue);
        if (!Proving(path))
        {
            path.Assume(Ranges.Int(whole));
        }

        return new IntSym(whole);
    }

    private Sym FloatOrder(CorePrimitive primitive, List<Sym> values, PathState path) =>
        values is [FloatSym left, FloatSym right]
            ? new BoolSym(FloatTerms.Compare(primitive.Operation, left.Pattern, right.Pattern))
            : Limited(Limits.Unknown, primitive.Type, "value", path);

    private Sym FloatClass(CorePrimitive primitive, List<Sym> values, PathState path) =>
        values is [FloatSym value]
            ? new BoolSym(primitive.Operation == CoreOperation.FloatIsNaN ? FloatTerms.IsNaN(value.Pattern) : FloatTerms.IsFinite(value.Pattern))
            : Limited(Limits.Unknown, primitive.Type, "value", path);

    private string? FloatLimit(Term part) =>
        part.Kind == TermKind.Apply && (FloatTerms.IsHead(part.Head) || part.Head == XorHead) && floatLimits.TryGetValue(part.Text, out string? limit) ? limit : null;

    private ListSym? FloatList(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.ListMake when primitive.Type.Arguments is [{ Kind: CoreTypeKind.FloatType } element]:
            {
                Term list = Term.Name(names.Fresh("list"));
                path.Assume(Formula.Equal(Len(list), Term.Number(values.Count)));
                for (int i = 0; i < values.Count; i++)
                {
                    if (values[i] is FloatSym item)
                    {
                        path.Assume(Formula.Equal(At(list, Term.Number(i)), item.Pattern));
                    }
                }

                return new ListSym(list, Zero, Len(list), element)
                {
                    Written = values.Count,
                    Items = values.All(static v => v is FloatSym) ? [.. values] : null,
                };
            }

            case CoreOperation.ListPush when values is [ListSym { Element.Kind: CoreTypeKind.FloatType } list, Sym pushed]:
            {
                ListSym made = Copied(list, null, Term.Add(list.Length, Term.Number(BigInteger.One)), pushed, path);
                if (pushed is FloatSym item)
                {
                    path.Assume(Formula.Equal(At(made.List, list.Length), item.Pattern));
                }

                return made;
            }

            case CoreOperation.ListSet when values is [ListSym { Element.Kind: CoreTypeKind.FloatType } list, IntSym index, Sym placed]:
            {
                IndexGuard(primitive, Inside(list, index.Term), [index.Term], path, promise);
                ListSym made = Copied(list, index.Term, list.Length, placed, path);
                if (placed is FloatSym item)
                {
                    path.Assume(Formula.Equal(At(made.List, index.Term), item.Pattern));
                }

                return made;
            }

            default:
                return null;
        }
    }
}
