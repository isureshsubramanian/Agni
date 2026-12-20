using System.Globalization;
using System.Numerics;
using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelFloatAgreementTests
{
    private const int RandomRowsPerOperation = 2_000;

    private static readonly long[] EdgePatterns =
    [
        0L,
        long.MinValue,
        1L,
        long.MinValue + 1,
        0x000F_FFFF_FFFF_FFFFL,
        0x0010_0000_0000_0000L,
        0x0010_0000_0000_0001L,
        0x7FEF_FFFF_FFFF_FFFFL,
        0x7FEF_FFFF_FFFF_FFFEL,
        0x7FE0_0000_0000_0000L,
        0x7FF0_0000_0000_0000L,
        unchecked((long)0xFFF0_0000_0000_0000UL),
        0x7FF8_0000_0000_0000L,
        0x7FF0_0000_0000_0001L,
        unchecked((long)0xFFF8_0000_0000_0000UL),
        BitConverter.DoubleToInt64Bits(1.0),
        BitConverter.DoubleToInt64Bits(-1.0),
        BitConverter.DoubleToInt64Bits(1.5),
        BitConverter.DoubleToInt64Bits(2.0),
        BitConverter.DoubleToInt64Bits(2.5),
        BitConverter.DoubleToInt64Bits(-2.5),
        BitConverter.DoubleToInt64Bits(0.5),
        BitConverter.DoubleToInt64Bits(0.1),
        BitConverter.DoubleToInt64Bits(0.2),
        BitConverter.DoubleToInt64Bits(0.3),
        BitConverter.DoubleToInt64Bits(3.0),
        BitConverter.DoubleToInt64Bits(-7.5),
        BitConverter.DoubleToInt64Bits(0.49999999999999994),
        BitConverter.DoubleToInt64Bits(9007199254740992.0),
        BitConverter.DoubleToInt64Bits(9007199254740994.0),
        BitConverter.DoubleToInt64Bits(1.0 + Math.ScaleB(1.0, -52)),
        BitConverter.DoubleToInt64Bits(Math.ScaleB(1.0, 1023)),
        BitConverter.DoubleToInt64Bits(Math.ScaleB(1.0, -1022)),
        BitConverter.DoubleToInt64Bits(Math.ScaleB(-1.0, 970)),
        long.MaxValue,
        long.MinValue + 0x7FF0_0000_0000_0001L,
    ];

    private static readonly long[] EdgeWholeNumbers =
    [
        0, 1, -1, 2, 3, -3, long.MaxValue, long.MinValue, long.MinValue + 1,
        (1L << 53) + 1, (1L << 53) - 1, (1L << 53) + 3, -((1L << 53) + 1), (1L << 54) + 2, (1L << 54) + 6, (1L << 62) + 1, (1L << 62) + (1L << 9),
    ];

    [Test]
    private static async Task Kernel_decimal_arithmetic_agrees_with_dotnet_double_bit_for_bit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var random = new Random(25_03);
        int rows = 0;
        string[] binary = ["fadd", "fsub", "fmul", "fdiv", "frem"];
        foreach (string head in binary)
        {
            foreach (long a in EdgePatterns)
            {
                foreach (long b in EdgePatterns)
                {
                    ExpectBinary(head, a, b);
                    rows++;
                }
            }

            for (int i = 0; i < RandomRowsPerOperation; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long a = Pattern(random, null);
                long b = Pattern(random, a);
                ExpectBinary(head, a, b);
                rows++;
            }
        }

        foreach (long a in EdgePatterns)
        {
            ExpectUnary(a);
            rows++;
        }

        foreach (long n in EdgeWholeNumbers)
        {
            ExpectFromWhole(n);
            rows++;
        }

        for (int i = 0; i < RandomRowsPerOperation; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExpectUnary(Pattern(random, null));
            ExpectFromWhole(WholeNumber(random));
            rows++;
        }

        Check.True(rows > 5 * RandomRowsPerOperation, $"{rows} rows were compared");
    }

    private static void ExpectBinary(string head, long a, long b)
    {
        double x = BitConverter.Int64BitsToDouble(a);
        double y = BitConverter.Int64BitsToDouble(b);
        double result = head switch
        {
            "fadd" => x + y,
            "fsub" => x - y,
            "fmul" => x * y,
            "fdiv" => x / y,
            _ => x % y,
        };
        string term = $"({head} {Word(a)} {Word(b)})";
        if (double.IsNaN(result))
        {
            ExpectRefused(term, "0");
            return;
        }

        ExpectValue(term, Word(BitConverter.DoubleToInt64Bits(result)));
    }

    private static void ExpectUnary(long a)
    {
        double x = BitConverter.Int64BitsToDouble(a);
        ExpectValue($"(fval {Word(a)})", Units(x).ToString(CultureInfo.InvariantCulture));
        string round = $"(fto {Word(a)})";
        if (double.IsFinite(x))
        {
            BigInteger whole = new(Math.Round(x, MidpointRounding.AwayFromZero));
            ExpectValue(round, whole.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            ExpectRefused(round, "0");
        }
    }

    private static void ExpectFromWhole(long n) =>
        ExpectValue($"(ffrom {Word(n)})", Word(BitConverter.DoubleToInt64Bits(n)));

    private static void ExpectValue(string term, string value)
    {
        KernelResult result = Run(term, value);
        Check.True(result.IsAccepted, $"eval {term} gives {value} as .NET does: {result.Reason}");
    }

    private static void ExpectRefused(string term, string value)
    {
        KernelResult result = Run(term, value);
        Check.True(!result.IsAccepted && result.Step == 2, $"eval {term} must be refused at step 2: {result.Reason}");
    }

    private static KernelResult Run(string term, string value)
    {
        string goal = $"(= {term} {value})";
        return ProofKernel.Check(
            goal,
            [],
            KernelTrapTests.Certificate($"1 goal : (not {goal})", $"2 eval {term} : {goal}", "3 contra #2 #1 : false"));
    }

    private static BigInteger Units(double x)
    {
        if (double.IsNaN(x))
        {
            return BigInteger.Zero;
        }

        if (double.IsInfinity(x))
        {
            BigInteger infinity = BigInteger.Pow(2, 2098);
            return x > 0 ? infinity : -infinity;
        }

        if (x == 0)
        {
            return BigInteger.Zero;
        }

        int scale = Math.Min(1074, 52 - Math.ILogB(x));
        BigInteger scaled = new(Math.ScaleB(x, scale));
        return scaled * BigInteger.Pow(2, 1074 - scale);
    }

    private static long Pattern(Random random, long? partner)
    {
        int kind = random.Next(partner is null ? 6 : 8);
        long sign = random.Next(2) == 0 ? 0 : long.MinValue;
        long fraction = random.NextInt64(1L << 52);
        return kind switch
        {
            0 => random.NextInt64(long.MinValue, long.MaxValue),
            1 => EdgePatterns[random.Next(EdgePatterns.Length)],
            2 => sign | ((long)random.Next(4) << 52) | fraction,
            3 => sign | ((long)random.Next(2038, 2047) << 52) | fraction,
            4 => sign | ((long)random.Next(1023 - 60, 1023 + 60) << 52) | (fraction & ~((1L << random.Next(40, 52)) - 1)),
            5 => BitConverter.DoubleToInt64Bits(random.Next(-1000, 1000)),
            6 => unchecked(partner.GetValueOrDefault() + random.Next(-3, 4)),
            _ => partner.GetValueOrDefault() ^ long.MinValue,
        };
    }

    private static long WholeNumber(Random random) => random.Next(3) switch
    {
        0 => random.NextInt64(long.MinValue, long.MaxValue),
        1 => random.NextInt64(-(1L << 55), 1L << 55),
        _ => random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(0, 63),
    };

    private static string Word(long value) => value.ToString(CultureInfo.InvariantCulture);
}
