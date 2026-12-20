using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

internal static class FloatRuleFacts
{
    public const string Add = "fadd";

    public const string Subtract = "fsub";

    public const string Multiply = "fmul";

    public const string Divide = "fdiv";

    public const string Remainder = "frem";

    public const string FromWhole = "ffrom";

    public const string ToWhole = "fto";

    public const string Value = "fval";

    public static readonly BigInteger Min64 = -BigInteger.Pow(2, 63);

    public static readonly BigInteger Max64 = BigInteger.Pow(2, 63) - 1;

    public static readonly BigInteger PositiveInfinity = BigInteger.Pow(2, 63) - BigInteger.Pow(2, 52);

    public static readonly BigInteger NegativeInfinity = -BigInteger.Pow(2, 52);

    public static readonly BigInteger MaxFinite = PositiveInfinity - 1;

    public static readonly BigInteger MostNegativeFinite = NegativeInfinity - 1;

    public static readonly BigInteger LeastNaN = PositiveInfinity + 1;

    public static readonly BigInteger Unit = BigInteger.Pow(2, 1074);

    public static readonly BigInteger MaxUnits = (BigInteger.Pow(2, 53) - 1) * BigInteger.Pow(2, 2045);

    public static readonly BigInteger Overflow = BigInteger.Pow(2, 2098) - BigInteger.Pow(2, 2044);

    public static readonly BigInteger InfinityValue = BigInteger.Pow(2, 2098);

    private static readonly BigInteger Two53 = BigInteger.Pow(2, 53);

    private static readonly BigInteger Two54 = BigInteger.Pow(2, 54);

    private static readonly BigInteger Two52 = BigInteger.Pow(2, 52);

    public static bool IsOperation(Term term) =>
        term.Kind == TermKind.Apply && term.Args.Count == 2 && term.Head is Add or Subtract or Multiply or Divide or Remainder;

    public static bool IsExact(Term term) =>
        (term.Kind == TermKind.Apply && term.Args.Count == 2 && term.Head is Add or Subtract or Multiply or Divide)
        || IsFromWhole(term);

    public static bool IsFromWhole(Term term) => term.Kind == TermKind.Apply && term.Args.Count == 1 && term.Head == FromWhole;

    public static bool IsToWhole(Term term) => term.Kind == TermKind.Apply && term.Args.Count == 1 && term.Head == ToWhole;

    public static bool IsValue(Term term) => term.Kind == TermKind.Apply && term.Args.Count == 1 && term.Head == Value;

    public static bool IsNegation(Term term) =>
        term.Kind == TermKind.Apply && term.Args.Count == 2 && term.Head == KnownBits.Xor && term.Args[1].IsNumber && term.Args[1].Value == Min64;

    public static bool IsFloatHead(Term term) =>
        term.Kind == TermKind.Apply && (term.Head is Add or Subtract or Multiply or Divide or Remainder or FromWhole or ToWhole or Value || IsNegation(term));

    public static Term Fv(Term v) => Term.Apply(Value, [v]);

    private static Term Num(BigInteger value) => Term.Number(value);

    private static Term Plus(Term a, Term b) => Term.Exact(TermKind.Add, a, b);

    private static Term Minus(Term a, Term b) => Term.Exact(TermKind.Subtract, a, b);

    private static Term Times(Term a, Term b) => Term.Exact(TermKind.Multiply, a, b);

    private static Formula Between(BigInteger low, Term v, BigInteger high) =>
        Formula.And(Formula.AtMost(Num(low), v), Formula.AtMost(v, Num(high)));

    public static Formula InRange(Term v) => Between(Min64, v, Max64);

    public static Formula NaN(Term v) => Formula.Or(Between(LeastNaN, v, Max64), Between(NegativeInfinity + 1, v, BigInteger.MinusOne));

    public static Formula Fin(Term v) => Formula.Or(Between(BigInteger.Zero, v, MaxFinite), Between(Min64, v, MostNegativeFinite));

    private static Formula Nzf(Term v) => Formula.Or(Between(BigInteger.One, v, MaxFinite), Between(Min64 + 1, v, MostNegativeFinite));

    private static Formula PInf(Term v) => Formula.Equal(v, Num(PositiveInfinity));

    private static Formula NInf(Term v) => Formula.Equal(v, Num(NegativeInfinity));

    private static Formula Inf(Term v) => Formula.Or(PInf(v), NInf(v));

    private static Formula Zero(Term v) => Formula.Or(Formula.Equal(v, Num(BigInteger.Zero)), Formula.Equal(v, Num(Min64)));

    private static Formula All(params Formula[] parts)
    {
        Formula result = parts[^1];
        for (int i = parts.Length - 2; i >= 0; i--)
        {
            result = Formula.And(parts[i], result);
        }

        return result;
    }

    public static Formula Kind(Term a)
    {
        Term value = Fv(a);
        Term zero = Num(BigInteger.Zero);
        return Formula.Implies(
            InRange(a),
            All(
                Formula.Or(NaN(a), Formula.Or(Fin(a), Formula.Or(PInf(a), NInf(a)))),
                Formula.Implies(Fin(a), Formula.And(Formula.AtMost(Num(-MaxUnits), value), Formula.AtMost(value, Num(MaxUnits)))),
                Formula.Implies(PInf(a), Formula.Equal(value, Num(InfinityValue))),
                Formula.Implies(NInf(a), Formula.Equal(value, Num(-InfinityValue))),
                Formula.Implies(NaN(a), Formula.Equal(value, zero)),
                Formula.Implies(Formula.And(Formula.Below(zero, a), Formula.Below(a, Num(PositiveInfinity))), Formula.Below(zero, value)),
                Formula.Implies(Formula.And(Formula.Below(Num(Min64), a), Formula.Below(a, Num(NegativeInfinity))), Formula.Below(value, zero)),
                Formula.Implies(Zero(a), Formula.Equal(value, zero)),
                Formula.Equal(Fv(Term.Apply(KnownBits.Xor, [a, Num(Min64)])), Minus(zero, value))));
    }

    public static Formula Special(Term r)
    {
        Term a = r.Args[0];
        Term b = r.Args[1];
        Formula[] rows = r.Head switch
        {
            Add =>
            [
                Formula.Implies(Formula.Or(NaN(a), NaN(b)), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(PInf(a), NInf(b)), Formula.And(NInf(a), PInf(b))), NaN(r)),
                Formula.Implies(Formula.And(PInf(a), Formula.Or(Fin(b), PInf(b))), PInf(r)),
                Formula.Implies(Formula.And(NInf(a), Formula.Or(Fin(b), NInf(b))), NInf(r)),
                Formula.Implies(Formula.And(Fin(a), PInf(b)), PInf(r)),
                Formula.Implies(Formula.And(Fin(a), NInf(b)), NInf(r)),
            ],
            Subtract =>
            [
                Formula.Implies(Formula.Or(NaN(a), NaN(b)), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(PInf(a), PInf(b)), Formula.And(NInf(a), NInf(b))), NaN(r)),
                Formula.Implies(Formula.And(PInf(a), Formula.Or(Fin(b), NInf(b))), PInf(r)),
                Formula.Implies(Formula.And(NInf(a), Formula.Or(Fin(b), PInf(b))), NInf(r)),
                Formula.Implies(Formula.And(Fin(a), PInf(b)), NInf(r)),
                Formula.Implies(Formula.And(Fin(a), NInf(b)), PInf(r)),
            ],
            Multiply =>
            [
                Formula.Implies(Formula.Or(NaN(a), NaN(b)), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(Inf(a), Zero(b)), Formula.And(Zero(a), Inf(b))), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(Inf(a), Formula.Or(Inf(b), Nzf(b))), Formula.And(Nzf(a), Inf(b))), Inf(r)),
                Sign(r, a, b),
            ],
            Divide =>
            [
                Formula.Implies(Formula.Or(NaN(a), NaN(b)), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(Inf(a), Inf(b)), Formula.And(Zero(a), Zero(b))), NaN(r)),
                Formula.Implies(Formula.Or(Formula.And(Inf(a), Fin(b)), Formula.And(Nzf(a), Zero(b))), Inf(r)),
                Formula.Implies(Formula.And(Fin(a), Inf(b)), Zero(r)),
                Sign(r, a, b),
            ],
            _ =>
            [
                Formula.Implies(Formula.Or(NaN(a), NaN(b)), NaN(r)),
                Formula.Implies(Formula.Or(Inf(a), Zero(b)), NaN(r)),
                Formula.Implies(Formula.And(Fin(a), Inf(b)), Formula.Equal(r, a)),
                Formula.Implies(
                    Formula.And(Fin(a), Nzf(b)),
                    All(
                        Fin(r),
                        Formula.Equal(Fv(r), Term.Remainder(Fv(a), Fv(b))),
                        Formula.Implies(Formula.AtMost(Num(BigInteger.Zero), a), Formula.AtMost(Num(BigInteger.Zero), r)),
                        Formula.Implies(Formula.Below(a, Num(BigInteger.Zero)), Formula.Below(r, Num(BigInteger.Zero))))),
            ],
        };
        return Formula.And(InRange(r), Formula.Implies(Formula.And(InRange(a), InRange(b)), All(rows)));
    }

    private static Formula Sign(Term r, Term a, Term b)
    {
        Term zero = Num(BigInteger.Zero);
        return Formula.Implies(
            Formula.Not(NaN(r)),
            All(
                Formula.Implies(Formula.And(Formula.AtMost(zero, a), Formula.AtMost(zero, b)), Formula.AtMost(zero, r)),
                Formula.Implies(Formula.And(Formula.Below(a, zero), Formula.Below(b, zero)), Formula.AtMost(zero, r)),
                Formula.Implies(Formula.And(Formula.AtMost(zero, a), Formula.Below(b, zero)), Formula.Below(r, zero)),
                Formula.Implies(Formula.And(Formula.Below(a, zero), Formula.AtMost(zero, b)), Formula.Below(r, zero))));
    }

    public static Formula Round(Term r)
    {
        (Term n, Term d, Formula[] fins) = Exact(r);
        Term fr = Fv(r);
        Term zero = Num(BigInteger.Zero);
        Term errorBound = Plus(Times(Num(2), n), Times(Num(Two53), d));
        Term errorBoundNegative = Plus(Times(Num(-2), n), Times(Num(Two53), d));
        Term above = Times(Num(Two54), Minus(Times(d, fr), n));
        Term below = Times(Num(Two54), Minus(n, Times(d, fr)));
        Formula finite = All(
            Fin(r),
            Formula.Implies(Formula.AtMost(zero, n), Formula.AtMost(zero, fr)),
            Formula.Implies(Formula.AtMost(n, zero), Formula.AtMost(fr, zero)),
            Formula.Implies(Formula.AtMost(zero, n), Formula.And(Formula.AtMost(above, errorBound), Formula.AtMost(below, errorBound))),
            Formula.Implies(Formula.AtMost(n, zero), Formula.And(Formula.AtMost(above, errorBoundNegative), Formula.AtMost(below, errorBoundNegative))));
        Formula result = All(
            Formula.Implies(Formula.AtMost(Times(d, Num(Overflow)), n), PInf(r)),
            Formula.Implies(Formula.AtMost(n, Times(d, Num(-Overflow))), NInf(r)),
            Formula.Implies(Formula.And(Formula.Below(Times(d, Num(-Overflow)), n), Formula.Below(n, Times(d, Num(Overflow)))), finite));
        return fins.Length == 0 ? result : Formula.Implies(All(fins), result);
    }

    public static Formula Near(Term r, Term c, int k, int side)
    {
        (Term n, Term d, Formula[] fins) = Exact(r);
        Term valueOfC = Fv(c);
        Term a = k > 0 ? Times(Num(BigInteger.Pow(2, k)), valueOfC) : valueOfC;
        var conditions = new List<Formula>(fins) { Fin(c) };
        Term lhs = Times(d, a);
        Term rhs = n;
        Term fr = Fv(r);
        if (k > 0)
        {
            conditions.Add(Formula.AtMost(Num(-MaxUnits), a));
            conditions.Add(Formula.AtMost(a, Num(MaxUnits)));
        }
        else if (k < 0)
        {
            Term scale = Num(BigInteger.Pow(2, -k));
            conditions.Add(Formula.Equal(Term.Remainder(valueOfC, scale), Num(BigInteger.Zero)));
            rhs = Times(scale, n);
            fr = Times(scale, fr);
        }

        conditions.Add(side == 1 ? Formula.AtMost(lhs, rhs) : Formula.AtMost(rhs, lhs));
        Formula conclusion = side == 1 ? Formula.AtMost(a, fr) : Formula.AtMost(fr, a);
        return Formula.Implies(All([.. conditions]), conclusion);
    }

    public static string NearArguments(Term r, Term c, int k, int side) =>
        r.Text + " " + c.Text + " " + k.ToString(CultureInfo.InvariantCulture) + " " + side.ToString(CultureInfo.InvariantCulture);

    public static Formula Monotone(Term r, Term r2)
    {
        (Term n, Term d, Formula[] fins) = Exact(r);
        (Term n2, Term d2, Formula[] fins2) = Exact(r2);
        var conditions = new List<Formula>(fins);
        conditions.AddRange(fins2);
        conditions.Add(Formula.AtMost(Times(n, d2), Times(n2, d)));
        return Formula.Implies(All([.. conditions]), Formula.AtMost(Fv(r), Fv(r2)));
    }

    public static Formula Conversions(Term a)
    {
        Term fromWhole = Term.Apply(FromWhole, [a]);
        Term whole = Term.Apply(ToWhole, [a]);
        Term unit = Num(Unit);
        Term value = Fv(a);
        Term twice = Times(Num(2), value);
        Term twiceWhole = Times(Num(2), Times(unit, whole));
        Term low = Minus(twiceWhole, unit);
        Term high = Plus(twiceWhole, unit);
        Formula exact = Formula.Implies(
            Formula.And(Formula.AtMost(Num(-Two53), a), Formula.AtMost(a, Num(Two53))),
            Formula.And(Fin(fromWhole), Formula.Equal(Fv(fromWhole), Times(unit, a))));
        Formula positive = Formula.Implies(Formula.AtMost(Num(BigInteger.Zero), value), Formula.And(Formula.AtMost(low, twice), Formula.Below(twice, high)));
        Formula negative = Formula.Implies(Formula.AtMost(value, Num(BigInteger.Zero)), Formula.And(Formula.Below(low, twice), Formula.AtMost(twice, high)));
        return Formula.And(exact, Formula.Implies(Fin(a), Formula.And(positive, negative)));
    }

    public static (Term N, Term D, Formula[] Fins) Exact(Term r)
    {
        if (r.Head == FromWhole)
        {
            return (Times(Num(Unit), r.Args[0]), Num(BigInteger.One), []);
        }

        Term a = r.Args[0];
        Term b = r.Args[1];
        Term va = Fv(a);
        Term vb = Fv(b);
        return r.Head switch
        {
            Add => (Plus(va, vb), Num(BigInteger.One), [Fin(a), Fin(b)]),
            Subtract => (Minus(va, vb), Num(BigInteger.One), [Fin(a), Fin(b)]),
            Multiply => (Times(va, vb), Num(Unit), [Fin(a), Fin(b)]),
            _ => (Times(Times(Num(Unit), va), vb), Times(vb, vb), [Fin(a), Fin(b), Formula.Not(Formula.Equal(vb, Num(BigInteger.Zero)))]),
        };
    }

    public static BigInteger Units(long bits)
    {
        ulong raw = unchecked((ulong)bits);
        int exponent = (int)((raw >> 52) & 0x7FF);
        BigInteger fraction = raw & ((1UL << 52) - 1);
        if (exponent == 2047)
        {
            return fraction.IsZero ? ((raw >> 63) == 1 ? -InfinityValue : InfinityValue) : BigInteger.Zero;
        }

        BigInteger magnitude = exponent == 0 ? fraction : (Two52 + fraction) << (exponent - 1);
        return (raw >> 63) == 1 ? -magnitude : magnitude;
    }

    public static long? PatternOf(BigInteger units)
    {
        if (units.IsZero)
        {
            return 0;
        }

        BigInteger magnitude = BigInteger.Abs(units);
        if (magnitude > MaxUnits)
        {
            return null;
        }

        BigInteger pattern;
        if (magnitude < Two52)
        {
            pattern = magnitude;
        }
        else
        {
            int top = (int)(magnitude.GetBitLength() - 1);
            BigInteger step = BigInteger.One << (top - 52);
            if (!(magnitude % step).IsZero)
            {
                return null;
            }

            pattern = (new BigInteger(top - 51) << 52) + ((magnitude / step) - Two52);
        }

        long bits = (long)pattern;
        long signed = units.Sign < 0 ? bits | long.MinValue : bits;
        return Units(signed) == units ? signed : null;
    }

    public static BigInteger? Evaluate(Term term)
    {
        if (term.IsNumber)
        {
            return term.Value;
        }

        if (term.Kind != TermKind.Apply)
        {
            return null;
        }

        var values = new List<BigInteger>();
        foreach (Term argument in term.Args)
        {
            if (Evaluate(argument) is not { } value)
            {
                return null;
            }

            values.Add(value);
        }

        if (term.Head == FromWhole)
        {
            return values[0] >= Min64 && values[0] <= Max64 ? BitConverter.DoubleToInt64Bits((long)values[0]) : null;
        }

        if (values.Exists(static v => v < Min64 || v > Max64))
        {
            return null;
        }

        if (term.Head == Value)
        {
            return Units((long)values[0]);
        }

        if (IsNegation(term))
        {
            return (long)values[0] ^ long.MinValue;
        }

        double x = BitConverter.Int64BitsToDouble((long)values[0]);
        if (term.Head == ToWhole)
        {
            return double.IsFinite(x) ? new BigInteger(Math.Round(x, MidpointRounding.AwayFromZero)) : null;
        }

        if (values.Count != 2 || !IsOperation(term))
        {
            return null;
        }

        double y = BitConverter.Int64BitsToDouble((long)values[1]);
        double result = term.Head switch
        {
            Add => x + y,
            Subtract => x - y,
            Multiply => x * y,
            Divide => x / y,
            _ => x % y,
        };
        return double.IsNaN(result) ? null : BitConverter.DoubleToInt64Bits(result);
    }
}
