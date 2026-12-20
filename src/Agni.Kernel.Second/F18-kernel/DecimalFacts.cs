using System.Numerics;
using static Agni.Kernel.Second.DecimalValues;
using static Agni.Kernel.Second.Node;
using static Agni.Kernel.Second.RuleFormula;

namespace Agni.Kernel.Second;

internal static class DecimalFacts
{
    private static Node Fv(Node a) => Operation("fval", a);
    private static Node Range(Node a, BigInteger low, BigInteger high) => And(Le(Integer(low), a), Le(a, Integer(high)));
    private static Node InRange(Node a) => Range(a, MinPattern, MaxPattern);
    private static Node NaN(Node a) => Or(Range(a, PositiveInfinity + 1, MaxPattern), Range(a, NegativeInfinity + 1, -1));
    private static Node Fin(Node a) => Or(Range(a, 0, PositiveInfinity - 1), Range(a, MinPattern, NegativeInfinity - 1));
    private static Node Nzf(Node a) => Or(Range(a, 1, PositiveInfinity - 1), Range(a, MinPattern + 1, NegativeInfinity - 1));
    private static Node PInf(Node a) => Eq(a, Integer(PositiveInfinity));
    private static Node NInf(Node a) => Eq(a, Integer(NegativeInfinity));
    private static Node Inf(Node a) => Or(PInf(a), NInf(a));
    private static Node Zero(Node a) => Or(Eq(a, Integer(0)), Eq(a, Integer(MinPattern)));
    private static Node Add(Node a, Node b) => Operation("+", a, b);
    private static Node Sub(Node a, Node b) => Operation("-", a, b);
    private static Node Mul(Node a, Node b) => Operation("*", a, b);

    internal static Node Build(string rule, Node a, Node? b, int scale, int direction) => rule switch
    {
        "fkind" => Kind(a),
        "fspecial" => Special(a),
        "fround" => Round(a, Exact(a)),
        "fnear" => Near(a, b!, Exact(a), scale, direction),
        "fmono" => Monotone(a, b!),
        "fconv" => Conversion(a),
        _ => throw new InvalidProofException("Unknown decimal rule."),
    };

    private static Node Kind(Node a)
    {
        Node value = Fv(a);
        Node zero = Integer(0);
        return Implies(InRange(a), And(
            Or(NaN(a), Or(Fin(a), Or(PInf(a), NInf(a)))),
            Implies(Fin(a), Range(value, -MaxFiniteValue, MaxFiniteValue)),
            Implies(PInf(a), Eq(value, Integer(InfinityValue))),
            Implies(NInf(a), Eq(value, Integer(-InfinityValue))),
            Implies(NaN(a), Eq(value, zero)),
            Implies(And(Lt(zero, a), Lt(a, Integer(PositiveInfinity))), Lt(zero, value)),
            Implies(And(Lt(Integer(MinPattern), a), Lt(a, Integer(NegativeInfinity))), Lt(value, zero)),
            Implies(Zero(a), Eq(value, zero)),
            Eq(Fv(Operation("bxor", a, Integer(MinPattern))), Sub(zero, value))));
    }

    private static Node Sign(Node result, Node a, Node b)
    {
        Node zero = Integer(0);
        return Implies(Not(NaN(result)), And(
            Implies(And(Le(zero, a), Le(zero, b)), Le(zero, result)),
            Implies(And(Lt(a, zero), Lt(b, zero)), Le(zero, result)),
            Implies(And(Le(zero, a), Lt(b, zero)), Lt(result, zero)),
            Implies(And(Lt(a, zero), Le(zero, b)), Lt(result, zero))));
    }

    private static Node Special(Node r)
    {
        Reader.Require(r.Kind is "fadd" or "fsub" or "fmul" or "fdiv" or "frem", "Invalid operation for fspecial.");
        Node a = r.Children[0];
        Node b = r.Children[1];
        Node spreads = Implies(Or(NaN(a), NaN(b)), NaN(r));
        Node zero = Integer(0);
        Node[] rows = r.Kind switch
        {
            "fadd" => [
                spreads,
                Implies(Or(And(PInf(a), NInf(b)), And(NInf(a), PInf(b))), NaN(r)),
                Implies(And(PInf(a), Or(Fin(b), PInf(b))), PInf(r)),
                Implies(And(NInf(a), Or(Fin(b), NInf(b))), NInf(r)),
                Implies(And(Fin(a), PInf(b)), PInf(r)),
                Implies(And(Fin(a), NInf(b)), NInf(r)),
            ],
            "fsub" => [
                spreads,
                Implies(Or(And(PInf(a), PInf(b)), And(NInf(a), NInf(b))), NaN(r)),
                Implies(And(PInf(a), Or(Fin(b), NInf(b))), PInf(r)),
                Implies(And(NInf(a), Or(Fin(b), PInf(b))), NInf(r)),
                Implies(And(Fin(a), PInf(b)), NInf(r)),
                Implies(And(Fin(a), NInf(b)), PInf(r)),
            ],
            "fmul" => [
                spreads,
                Implies(Or(And(Inf(a), Zero(b)), And(Zero(a), Inf(b))), NaN(r)),
                Implies(Or(And(Inf(a), Or(Inf(b), Nzf(b))), And(Nzf(a), Inf(b))), Inf(r)),
                Sign(r, a, b),
            ],
            "fdiv" => [
                spreads,
                Implies(Or(And(Inf(a), Inf(b)), And(Zero(a), Zero(b))), NaN(r)),
                Implies(Or(And(Inf(a), Fin(b)), And(Nzf(a), Zero(b))), Inf(r)),
                Implies(And(Fin(a), Inf(b)), Zero(r)),
                Sign(r, a, b),
            ],
            _ => [
                spreads,
                Implies(Or(Inf(a), Zero(b)), NaN(r)),
                Implies(And(Fin(a), Inf(b)), Eq(r, a)),
                Implies(And(Fin(a), Nzf(b)), And(Fin(r), Eq(Fv(r), Operation("%", Fv(a), Fv(b))),
                    Implies(Le(zero, a), Le(zero, r)), Implies(Lt(a, zero), Lt(r, zero)))),
            ],
        };
        return And(InRange(r), Implies(And(InRange(a), InRange(b)), And(rows)));
    }

    private sealed record ExactOperation(Node Numerator, Node Denominator, Node[] Conditions);

    private static ExactOperation Exact(Node r)
    {
        Node one = Integer(1);
        Node unit = Integer(Unit);
        if (r.Kind == "ffrom")
        {
            return new(Mul(unit, r.Children[0]), one, []);
        }
        Reader.Require(r.Kind is "fadd" or "fsub" or "fmul" or "fdiv", "Invalid operation for finite rounding.");
        Node a = r.Children[0];
        Node b = r.Children[1];
        Node x = Fv(a);
        Node y = Fv(b);
        Node[] finite = [Fin(a), Fin(b)];
        return r.Kind switch
        {
            "fadd" => new(Add(x, y), one, finite),
            "fsub" => new(Sub(x, y), one, finite),
            "fmul" => new(Mul(x, y), unit, finite),
            _ => new(Mul(Mul(unit, x), y), Mul(y, y), [.. finite, Not(Eq(y, Integer(0)))]),
        };
    }

    private static Node Round(Node r, ExactOperation exact)
    {
        Node n = exact.Numerator;
        Node d = exact.Denominator;
        Node low = Mul(d, Integer(-Overflow));
        Node high = Mul(d, Integer(Overflow));
        Node zero = Integer(0);
        Node value = Fv(r);
        Node scaled = Mul(d, value);
        Node p54 = Integer(BigInteger.One << 54);
        Node forward = Mul(p54, Sub(scaled, n));
        Node backward = Mul(p54, Sub(n, scaled));
        Node allowance = Mul(Integer(BigInteger.One << 53), d);
        Node nonnegative = Le(zero, n);
        Node nonpositive = Le(n, zero);
        Node positiveError = Add(Mul(Integer(2), n), allowance);
        Node negativeError = Add(Mul(Integer(-2), n), allowance);
        Node finite = And(Fin(r),
            Implies(nonnegative, Le(zero, value)),
            Implies(nonpositive, Le(value, zero)),
            Implies(nonnegative, And(Le(forward, positiveError), Le(backward, positiveError))),
            Implies(nonpositive, And(Le(forward, negativeError), Le(backward, negativeError))));
        Node result = And(Implies(Le(high, n), PInf(r)),
            Implies(Le(n, low), NInf(r)),
            Implies(And(Lt(low, n), Lt(n, high)), finite));
        return exact.Conditions.Length == 0 ? result : Implies(And(exact.Conditions), result);
    }

    private static Node Near(Node r, Node c, ExactOperation exact, int scale, int direction)
    {
        Node value = Fv(c);
        Node numerator = exact.Numerator;
        Node rounded = Fv(r);
        List<Node> conditions = [.. exact.Conditions, Fin(c)];
        if (scale > 0)
        {
            value = Mul(Integer(BigInteger.One << scale), value);
            conditions.Add(Le(Integer(-MaxFiniteValue), value));
            conditions.Add(Le(value, Integer(MaxFiniteValue)));
        }
        else if (scale < 0)
        {
            Node factor = Integer(BigInteger.One << -scale);
            conditions.Add(Eq(Operation("%", value, factor), Integer(0)));
            numerator = Mul(factor, numerator);
            rounded = Mul(factor, rounded);
        }
        Node scaled = Mul(exact.Denominator, value);
        conditions.Add(direction == 1 ? Le(scaled, numerator) : Le(numerator, scaled));
        return Implies(And([.. conditions]), direction == 1 ? Le(value, rounded) : Le(rounded, value));
    }

    private static Node Monotone(Node r, Node r2)
    {
        Reader.Require(r.Kind == r2.Kind, "Operations must have the same head for fmono.");
        ExactOperation first = Exact(r);
        ExactOperation second = Exact(r2);
        Node order = Le(Mul(first.Numerator, second.Denominator), Mul(second.Numerator, first.Denominator));
        return Implies(And([.. first.Conditions, .. second.Conditions, order]), Le(Fv(r), Fv(r2)));
    }

    private static Node Conversion(Node a)
    {
        Node f = Operation("ffrom", a);
        Node w = Operation("fto", a);
        Node unit = Integer(Unit);
        Node two = Integer(2);
        Node zero = Integer(0);
        BigInteger exactLimit = BigInteger.One << 53;
        Node whole = Implies(Range(a, -exactLimit, exactLimit), And(Fin(f), Eq(Fv(f), Mul(unit, a))));
        Node value = Fv(a);
        Node twiceValue = Mul(two, value);
        Node twiceWhole = Mul(two, Mul(unit, w));
        Node low = Sub(twiceWhole, unit);
        Node high = Add(twiceWhole, unit);
        return And(whole, Implies(Fin(a), And(
            Implies(Le(zero, value), And(Le(low, twiceValue), Lt(twiceValue, high))),
            Implies(Le(value, zero), And(Lt(low, twiceValue), Le(twiceValue, high))))));
    }
}
