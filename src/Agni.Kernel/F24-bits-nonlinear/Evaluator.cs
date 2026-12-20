using System.Numerics;

namespace Agni.Kernel;

internal static class Evaluator
{
    private static readonly BigInteger Limit = BigInteger.Pow(2, ProofKernel.MaxBits);

    private static readonly BigInteger Word = BigInteger.Pow(2, 64);

    private static readonly BigInteger Half = BigInteger.Pow(2, 63);

    public static BigInteger Value(Node term, IReadOnlyDictionary<string, BigInteger> values)
    {
        BigInteger v = term.Kind switch
        {
            Kind.Int => term.Value,
            Kind.Name => values.TryGetValue(term.Head, out BigInteger given) ? given : throw new Refusal($"'{term.Head}' has no value here, so the term cannot be worked out"),
            Kind.Add => Value(term.A, values) + Value(term.B, values),
            Kind.Sub => Value(term.A, values) - Value(term.B, values),
            Kind.Mul => Value(term.A, values) * Value(term.B, values),
            Kind.Div or Kind.Rem => Divide(term.Kind, Value(term.A, values), Value(term.B, values)),
            Kind.Band => Value(term.A, values) & Value(term.B, values),
            Kind.Bor => Value(term.A, values) | Value(term.B, values),
            Kind.Bxor => Value(term.A, values) ^ Value(term.B, values),
            Kind.Shl or Kind.Shr => Shift(term.Kind, Value(term.A, values), Value(term.B, values)),
            Kind.Primitive when TextCoding.Handles(term.Head) => TextCoding.Value(term.Head, [.. term.Args.Select(arg => Value(arg, values))]),
            Kind.Primitive when FloatArithmetic.IsDecimalHead(term.Head) => FloatArithmetic.Evaluate(term.Head, [.. term.Args.Select(arg => Value(arg, values))]),
            Kind.Primitive => throw new Refusal($"the kernel cannot yet work out '({term.Head} ...)'"),
            _ => throw new Refusal($"a function application such as '({term.Head} ...)' cannot be worked out"),
        };
        Refusal.Unless(BigInteger.Abs(v) < Limit, $"a value worked out is 2^{ProofKernel.MaxBits} or more in size");
        return v;
    }

    public static bool Truth(Node formula, IReadOnlyDictionary<string, BigInteger> values)
    {
        switch (formula.Kind)
        {
            case Kind.True:
                return true;
            case Kind.False:
                return false;
            case Kind.Not:
                return !Truth(formula.A, values);
            case Kind.And or Kind.Or or Kind.Implies:
            {
                bool a = Truth(formula.A, values);
                return formula.Kind switch
                {
                    Kind.And => a && Truth(formula.B, values),
                    Kind.Or => a || Truth(formula.B, values),
                    _ => !a || Truth(formula.B, values),
                };
            }

            case Kind.Eq or Kind.Le or Kind.Lt:
            {
                BigInteger a = Value(formula.A, values);
                BigInteger b = Value(formula.B, values);
                return formula.Kind == Kind.Eq ? a == b : formula.Kind == Kind.Le ? a <= b : a < b;
            }

            default:
                throw new Refusal("a quantifier, a true-or-false name or a predicate cannot be worked out");
        }
    }

    private static BigInteger Divide(Kind kind, BigInteger a, BigInteger b)
    {
        Refusal.Unless(!b.IsZero, "a division or remainder by 0 cannot be worked out");
        return kind == Kind.Div ? BigInteger.Divide(a, b) : BigInteger.Remainder(a, b);
    }

    private static BigInteger Shift(Kind kind, BigInteger a, BigInteger k)
    {
        Refusal.Unless(k >= 0 && k <= 63, "a shift count must be from 0 to 63 to be worked out");
        BigInteger power = BigInteger.Pow(2, (int)k);
        if (kind == Kind.Shr)
        {
            BigInteger q = BigInteger.Divide(a, power);
            return a.Sign < 0 && !BigInteger.Remainder(a, power).IsZero ? q - 1 : q;
        }

        BigInteger w = (a * power) & (Word - 1);
        return w >= Half ? w - Word : w;
    }
}
