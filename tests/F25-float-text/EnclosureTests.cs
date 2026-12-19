using System.Numerics;
using Agni.Algebra;
using Agni.TestRunner;
using static Agni.Algebra.Enclosure;

namespace Agni.Tests;

public static class EnclosureTests
{
    private static readonly ulong[] EdgePatterns =
    [
        0, 0x8000000000000000, 1, 2, 3, 0x8000000000000001, 0x8000000000000003,
        0x000fffffffffffff, 0x800fffffffffffff, 0x0010000000000000, 0x8010000000000000,
        0x3fe0000000000000, 0xbfe0000000000000, 0x3ff0000000000000, 0xbff0000000000000,
        0x4000000000000000, 0xc000000000000000, 0x433fffffffffffff, 0x4340000000000000,
        0x4340000000000001, 0xc340000000000001, 0x7feffffffffffffe, 0x7fefffffffffffff,
        0xffefffffffffffff, 0x7ff0000000000000, 0xfff0000000000000, 0x7ff8000000001234,
        0xfff8000000005678, 0x7ff0000000000001,
    ];

    private static readonly Arithmetic[] ArithmeticRows = Enum.GetValues<Arithmetic>();
    private static readonly Comparison[] ComparisonRows = Enum.GetValues<Comparison>();

    [Test]
    public static Task EdgesAndSampledIntervals(CancellationToken cancellationToken)
    {
        foreach (ulong bits in EdgePatterns)
        {
            VerifyBits(bits);
        }

        (ulong Bits, Binary64Class Class, int Exponent, ulong Significand)[] decoding =
        [
            (0, Binary64Class.PositiveZero, -1074, 0),
            (0x8000000000000000, Binary64Class.NegativeZero, -1074, 0),
            (1, Binary64Class.Subnormal, -1074, 1),
            (0x0010000000000000, Binary64Class.Normal, -1074, 1UL << 52),
            (0x3ff0000000000000, Binary64Class.Normal, -52, 1UL << 52),
            (0x7fefffffffffffff, Binary64Class.Normal, 971, (1UL << 53) - 1),
        ];
        foreach (var row in decoding)
        {
            var value = new Binary64(row.Bits);
            Check.Equal(row.Class, value.Class);
            Check.Equal(row.Exponent, value.Exponent);
            Check.Equal(row.Significand, value.Significand);
            Rational exact = Rational.Create(row.Significand, BigInteger.One << Math.Max(0, -row.Exponent))
                * Rational.FromInteger(BigInteger.One << Math.Max(0, row.Exponent));
            Check.Equal(value.IsNegative ? -exact : exact, value.ToRational());
        }

        foreach (ulong left in EdgePatterns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ulong right in EdgePatterns)
            {
                VerifyIntervals([new Binary64(left).ToDouble()], [new Binary64(right).ToDouble()], preciseClasses: true);
            }
        }

        (double[] Left, double[] Right)[] intervals =
        [
            ([-100, -1, -0.0, 0, 1, 100], [-1, -double.Epsilon, -0.0, 0, double.Epsilon, 1]),
            ([0, 1, 100], [-100, -1, -0.0]),
            ([double.NegativeInfinity, -double.MaxValue, -1], [0, double.Epsilon, double.PositiveInfinity]),
            ([double.NaN, -0.0, double.Epsilon], [double.NaN, -2, 0]),
            ([Math.BitDecrement(long.MaxValue), long.MaxValue], [0.5, 1, 2]),
            ([double.Epsilon, 2 * double.Epsilon], [-2, 2]),
        ];
        foreach (var row in intervals)
        {
            VerifyIntervals(row.Left, row.Right);
        }

        Rational halfSmallest = Rational.Create(1, BigInteger.One << 1075);
        Rational overflowTie = Rational.FromInteger((BigInteger.One << 1024) - (BigInteger.One << 970));
        (Rational Exact, ulong Bits)[] rounding =
        [
            (halfSmallest, 0),
            (-halfSmallest, 0x8000000000000000),
            (halfSmallest * Rational.FromInteger(3), 2),
            (halfSmallest * Rational.FromInteger(5), 2),
            (halfSmallest * Rational.FromInteger((BigInteger.One << 53) - 1), 0x0010000000000000),
            (overflowTie - Rational.One, 0x7fefffffffffffff),
            (overflowTie, 0x7ff0000000000000),
            (-overflowTie + Rational.One, 0xffefffffffffffff),
            (-overflowTie, 0xfff0000000000000),
        ];
        foreach (var row in rounding)
        {
            Check.Equal(row.Bits, Binary64.RoundNearest(row.Exact).Bits);
        }

        Check.Equal(0x8000000000000000UL, Binary64.RoundNearest(Rational.Zero, negativeZero: true).Bits);
        Check.Equal(1UL, Binary64.RoundUp(halfSmallest).Bits);
        Check.Equal(0UL, Binary64.RoundDown(halfSmallest).Bits);
        Check.Equal(0x8000000000000000UL, Binary64.RoundUp(-halfSmallest).Bits);
        Check.Equal(0x8000000000000001UL, Binary64.RoundDown(-halfSmallest).Bits);
        Check.Equal(0x7fefffffffffffffUL, Binary64.RoundDown(overflowTie).Bits);
        Check.Equal(0xffefffffffffffffUL, Binary64.RoundUp(-overflowTie).Bits);

        VerifyFactsAndBudget(halfSmallest);
        VerifyOutwardBounds(halfSmallest + halfSmallest);
        VerifyRandom(128, cancellationToken);
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    public static Task LargeDifferentialSample(CancellationToken cancellationToken)
    {
        VerifyRandom(12_000, cancellationToken);
        return Task.CompletedTask;
    }

    private static void VerifyBits(ulong bits)
    {
        var binary = new Binary64(bits);
        double value = binary.ToDouble();
        Check.Equal(bits, Binary64.FromDouble(value).Bits);
        if (binary.ToRational() is { } rational)
        {
            Check.Equal(bits, Binary64.RoundNearest(rational, binary.IsNegative).Bits);
        }

        if (double.IsNaN(value))
        {
            Check.Equal(bits, binary.NextUp().Bits);
            Check.Equal(bits, binary.NextDown().Bits);
        }
        else
        {
            Check.Equal(Binary64.FromDouble(Math.BitIncrement(value)), binary.NextUp());
            Check.Equal(Binary64.FromDouble(Math.BitDecrement(value)), binary.NextDown());
        }
    }

    private static void VerifyFactsAndBudget(Rational halfSmallest)
    {
        var input = new Input("x");
        var negated = new Negate(input);
        var expression = new Binary(Arithmetic.Subtract, input, negated);
        var facts = new Dictionary<string, InputFacts>(StringComparer.Ordinal)
        {
            ["x"] = new(Classes.Finite, new Bounds(halfSmallest, halfSmallest + halfSmallest)),
        };
        int work = 2;
        Evaluation stopped = Evaluate(expression, facts, ref work);
        Check.Equal(Status.BudgetUsed, stopped.Status);
        Check.Equal(0, work);
        Check.True(stopped.Nodes is null, "A budget failure exposes no partial result.");

        work = 3;
        Evaluation complete = Evaluate(expression, facts, ref work);
        Check.Equal(Status.Complete, complete.Status);
        Check.Equal(0, work);
        Check.Equal(3, complete.Nodes!.Count);
        var root = (NumberResult)complete.Nodes[expression];
        Check.Equal(new Bounds(halfSmallest * Rational.FromInteger(4), halfSmallest * Rational.FromInteger(4)), root.FiniteBounds);
        var norm = (NumberResult)complete.Nodes[input];
        Check.Equal(new Bounds(halfSmallest + halfSmallest, halfSmallest + halfSmallest), norm.FiniteBounds);

        facts["x"] = new(Classes.Finite, new Bounds(halfSmallest, halfSmallest));
        work = 1;
        var empty = (NumberResult)Evaluate(input, facts, ref work).Nodes![input];
        Check.Equal(Classes.None, empty.Classes);
        Check.True(empty.FiniteBounds is null, "An empty binary64 input range has no finite bounds.");

        NumberExpression deep = input;
        for (int depth = 0; depth < 10_000; depth++)
        {
            deep = new Negate(deep);
        }

        work = 100;
        Check.Equal(Status.BudgetUsed, Evaluate(deep, facts, ref work).Status);
        Check.Equal(0, work);
    }

    private static void VerifyRandom(int count, CancellationToken cancellationToken)
    {
        var random = new Random(2501);
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            random.NextBytes(bytes);
            ulong left = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            random.NextBytes(bytes);
            ulong right = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            VerifyBits(left);
            VerifyBits(right);
            double a = new Binary64(left).ToDouble();
            double b = new Binary64(right).ToDouble();
            VerifyIntervals([a, Math.BitIncrement(a)], [b, Math.BitDecrement(b)]);

            long integer = random.NextInt64(long.MinValue, long.MaxValue);
            Check.Equal(Binary64.FromDouble((double)integer), Binary64.RoundNearest(Rational.FromInteger(integer)));
            long numerator = random.NextInt64(-(1L << 53), 1L << 53);
            long denominator = random.NextInt64(1, 1L << 53);
            Check.Equal(Binary64.FromDouble((double)numerator / denominator),
                Binary64.RoundNearest(Rational.Create(numerator, denominator)));
            int exponent = random.Next(-1129, 1025);
            Rational dyadic = exponent < 0
                ? Rational.Create(numerator, BigInteger.One << -exponent)
                : Rational.FromInteger((BigInteger)numerator << exponent);
            Check.Equal(Binary64.FromDouble(Math.ScaleB(numerator, exponent)), Binary64.RoundNearest(dyadic));
        }

        foreach (long integer in new long[]
        {
            long.MinValue, long.MaxValue, -(1L << 53) - 3, -(1L << 53) - 1, (1L << 53) - 1, (1L << 53) + 1, (1L << 53) + 3,
        })
        {
            Check.Equal(Binary64.FromDouble((double)integer), Binary64.RoundNearest(Rational.FromInteger(integer)));
        }
    }

    private static void VerifyOutwardBounds(Rational smallest)
    {
        var real = new Dictionary<string, InputFacts>(StringComparer.Ordinal);
        var one = new Constant(Binary64.FromDouble(1));
        var three = new Constant(Binary64.FromDouble(3));
        var quotient = (NumberResult)Result(new Binary(Arithmetic.Divide, one, three), real);
        Check.Equal(new Bounds(
            new Binary64(0x3fd5555555555555).ToRational()!,
            new Binary64(0x3fd5555555555556).ToRational()!), quotient.FiniteBounds);

        var epsilon = new Constant(new Binary64(1));
        var two = new Constant(Binary64.FromDouble(2));
        var underflow = (NumberResult)Result(new Binary(Arithmetic.Divide, epsilon, two), real);
        Check.Equal(new Bounds(Rational.Zero, smallest), underflow.FiniteBounds);
        Check.Equal(ZeroSigns.Positive, underflow.ZeroSigns);
        var underflowExpression = new Binary(Arithmetic.Divide, epsilon, two);
        var composed = new Binary(Arithmetic.Divide, one, underflowExpression);
        int work = 5;
        var result = (NumberResult)Evaluate(composed, real, ref work).Nodes![composed];
        Check.Equal(Classes.PositiveInfinity, result.Classes);
    }

    private static void VerifyIntervals(double[] left, double[] right, bool preciseClasses = false)
    {
        var x = new Input("x");
        var y = new Input("y");
        var facts = new Dictionary<string, InputFacts>(StringComparer.Ordinal)
        {
            ["x"] = FactsFor(left),
            ["y"] = FactsFor(right),
        };

        var negate = new Negate(x);
        var negation = (NumberResult)Result(negate, facts);
        foreach (double a in left)
        {
            VerifyContains(negation, -a, "negation", preciseClasses);
        }

        foreach (Arithmetic op in ArithmeticRows)
        {
            var result = (NumberResult)Result(new Binary(op, x, y), facts);
            foreach (double a in left)
            {
                foreach (double b in right)
                {
                    double expected = op switch
                    {
                        Arithmetic.Add => a + b,
                        Arithmetic.Subtract => a - b,
                        Arithmetic.Multiply => a * b,
                        Arithmetic.Divide => a / b,
                        _ => throw new InvalidOperationException(),
                    };
                    VerifyContains(result, expected, $"{a:R} {op} {b:R}", preciseClasses);
                }
            }
        }

        foreach (Comparison op in ComparisonRows)
        {
            var result = (ComparisonResult)Result(new Compare(op, x, y), facts);
            foreach (double a in left)
            {
                foreach (double b in right)
                {
                    bool expected = op switch
                    {
                        Comparison.Equal => a == b,
                        Comparison.NotEqual => a != b,
                        Comparison.Less => a < b,
                        Comparison.LessOrEqual => a <= b,
                        Comparison.Greater => a > b,
                        Comparison.GreaterOrEqual => a >= b,
                        _ => throw new InvalidOperationException(),
                    };
                    BooleanValues flag = expected ? BooleanValues.True : BooleanValues.False;
                    Check.True((result.Values & flag) != 0, $"{a:R} {op} {b:R} must permit {flag}.");
                    if (preciseClasses)
                    {
                        Check.Equal(flag, result.Values);
                    }
                }
            }
        }
    }

    private static NodeResult Result(Expression expression, Dictionary<string, InputFacts> facts)
    {
        int work = 3;
        return Evaluate(expression, facts, ref work).Nodes![expression];
    }

    private static InputFacts FactsFor(double[] values)
    {
        Classes classes = Classes.None;
        ZeroSigns zeros = ZeroSigns.None;
        double lower = double.PositiveInfinity;
        double upper = double.NegativeInfinity;
        foreach (double value in values)
        {
            classes |= ClassOf(value);
            if (double.IsFinite(value))
            {
                lower = Math.Min(lower, value);
                upper = Math.Max(upper, value);
                zeros |= ZerosOf(value);
            }
        }

        Bounds? bounds = double.IsFinite(lower)
            ? new Bounds(Binary64.FromDouble(lower).ToRational()!, Binary64.FromDouble(upper).ToRational()!)
            : null;
        return new InputFacts(classes, bounds, zeros);
    }

    private static Classes ClassOf(double value)
    {
        if (double.IsNaN(value))
        {
            return Classes.NaN;
        }

        return double.IsPositiveInfinity(value) ? Classes.PositiveInfinity
            : double.IsNegativeInfinity(value) ? Classes.NegativeInfinity : Classes.Finite;
    }

    private static ZeroSigns ZerosOf(double value) => value == 0
        ? double.IsNegative(value) ? ZeroSigns.Negative : ZeroSigns.Positive
        : ZeroSigns.None;

    private static void VerifyContains(NumberResult result, double value, string context, bool preciseClasses)
    {
        Classes expectedClass = ClassOf(value);
        Check.True((result.Classes & expectedClass) != 0, $"{context} gives {value:R} with class {expectedClass}.");
        ZeroSigns zeros = ZerosOf(value);
        Check.True((result.ZeroSigns & zeros) == zeros, $"{context} gives {zeros} zero.");
        if (preciseClasses)
        {
            Check.Equal(expectedClass, result.Classes, context);
            Check.Equal(zeros, result.ZeroSigns, context);
        }

        if (Binary64.FromDouble(value).ToRational() is { } exact)
        {
            Check.True(result.FiniteBounds is { } bounds && bounds.Lower <= exact && exact <= bounds.Upper,
                $"{context} gives {value:R} outside the finite bounds.");
        }
    }
}
