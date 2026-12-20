using System.Numerics;

namespace Agni.Kernel;

internal enum FloatClass
{
    Finite,
    Infinite,
    NaN,
}

internal readonly record struct Binary64(bool Negative, FloatClass Class, BigInteger Magnitude)
{
    public bool IsZero => Class == FloatClass.Finite && Magnitude.IsZero;

    public BigInteger Units => Negative ? -Magnitude : Magnitude;

    public Binary64 Negated => this with { Negative = !Negative };
}

internal static class FloatArithmetic
{
    private static readonly BigInteger Unit = BigInteger.Pow(2, 1074);

    private static readonly BigInteger InfinityValue = BigInteger.Pow(2, 2098);

    private static readonly BigInteger Two52 = BigInteger.Pow(2, 52);

    private static readonly BigInteger Two53 = BigInteger.Pow(2, 53);

    private static readonly BigInteger Two63 = BigInteger.Pow(2, 63);

    private static readonly BigInteger Two64 = BigInteger.Pow(2, 64);

    private static readonly BigInteger Min64 = -Two63;

    private static readonly BigInteger Max64 = Two63 - 1;

    public static bool IsDecimalHead(string head) =>
        head is "fadd" or "fsub" or "fmul" or "fdiv" or "frem" or "ffrom" or "fto" or "fval";

    public static BigInteger Evaluate(string head, IReadOnlyList<BigInteger> args) => head switch
    {
        "ffrom" => Round(args[0].Sign < 0, BigInteger.Abs(args[0]) * Unit, BigInteger.One),
        "fto" => ToWhole(Decode(args[0])),
        "fval" => ValueInUnits(Decode(args[0])),
        "fadd" => Add(Decode(args[0]), Decode(args[1])),
        "fsub" => Add(Decode(args[0]), Decode(args[1]).Negated),
        "fmul" => Multiply(Decode(args[0]), Decode(args[1])),
        "fdiv" => Divide(Decode(args[0]), Decode(args[1])),
        "frem" => Remainder(args[0], Decode(args[0]), Decode(args[1])),
        _ => throw new Refusal($"'{head}' is not a decimal head"),
    };

    public static Binary64 Decode(BigInteger pattern)
    {
        Refusal.Unless(pattern >= Min64 && pattern <= Max64, "a decimal pattern must lie from -2^63 to 2^63 - 1 to be worked out");
        BigInteger u = pattern.Sign < 0 ? pattern + Two64 : pattern;
        bool negative = u >= Two63;
        int exponent = (int)((u / Two52) % 2048);
        BigInteger fraction = u % Two52;
        if (exponent == 2047)
        {
            return new Binary64(negative, fraction.IsZero ? FloatClass.Infinite : FloatClass.NaN, BigInteger.Zero);
        }

        BigInteger magnitude = exponent == 0 ? fraction : (Two52 + fraction) * BigInteger.Pow(2, exponent - 1);
        return new Binary64(negative, FloatClass.Finite, magnitude);
    }

    public static BigInteger Round(bool negative, BigInteger p, BigInteger q)
    {
        BigInteger m = BigInteger.Zero;
        if (!p.IsZero)
        {
            int e = 0;
            if (p >= q * Two53)
            {
                int k = (int)(p.GetBitLength() - q.GetBitLength());
                while (q * BigInteger.Pow(2, k) > p)
                {
                    k--;
                }

                while (q * BigInteger.Pow(2, k + 1) <= p)
                {
                    k++;
                }

                e = k - 52;
            }

            BigInteger step = BigInteger.Pow(2, e);
            BigInteger d = q * step;
            BigInteger m0 = BigInteger.Divide(p, d);
            BigInteger twiceRest = 2 * (p - (m0 * d));
            bool down = twiceRest < d || (twiceRest == d && m0.IsEven);
            m = (down ? m0 : m0 + 1) * step;
        }

        return m >= InfinityValue ? Infinity(negative) : Encode(negative, m);
    }

    private static BigInteger Encode(bool negative, BigInteger m)
    {
        BigInteger bits = m;
        if (m >= Two52)
        {
            int big = (int)(m.GetBitLength() - 1);
            bits = ((big - 51) * Two52) + (m / BigInteger.Pow(2, big - 52)) - Two52;
        }

        return Signed(negative, bits);
    }

    private static BigInteger Signed(bool negative, BigInteger bits) => negative ? bits - Two63 : bits;

    private static BigInteger Infinity(bool negative) => Signed(negative, 2047 * Two52);

    private static BigInteger Zero(bool negative) => Encode(negative, BigInteger.Zero);

    private static void NotNaN(bool gives) =>
        Refusal.Unless(!gives, "the decimal operation gives NaN, whose pattern no rule names, so it cannot be worked out");

    private static BigInteger Add(Binary64 a, Binary64 b)
    {
        NotNaN(a.Class == FloatClass.NaN || b.Class == FloatClass.NaN);
        bool bothInfinite = a.Class == FloatClass.Infinite && b.Class == FloatClass.Infinite;
        NotNaN(bothInfinite && a.Negative != b.Negative);
        if (a.Class == FloatClass.Infinite || b.Class == FloatClass.Infinite)
        {
            return Infinity(a.Class == FloatClass.Infinite ? a.Negative : b.Negative);
        }

        BigInteger x = a.Units + b.Units;
        if (x.IsZero)
        {
            return Zero(a.IsZero && b.IsZero && a.Negative && b.Negative);
        }

        return Round(x.Sign < 0, BigInteger.Abs(x), BigInteger.One);
    }

    private static BigInteger Multiply(Binary64 a, Binary64 b)
    {
        NotNaN(a.Class == FloatClass.NaN || b.Class == FloatClass.NaN);
        NotNaN((a.Class == FloatClass.Infinite && b.IsZero) || (b.Class == FloatClass.Infinite && a.IsZero));
        bool negative = a.Negative != b.Negative;
        if (a.Class == FloatClass.Infinite || b.Class == FloatClass.Infinite)
        {
            return Infinity(negative);
        }

        return Round(negative, a.Magnitude * b.Magnitude, Unit);
    }

    private static BigInteger Divide(Binary64 a, Binary64 b)
    {
        NotNaN(a.Class == FloatClass.NaN || b.Class == FloatClass.NaN);
        NotNaN(a.Class == FloatClass.Infinite && b.Class == FloatClass.Infinite);
        NotNaN(a.IsZero && b.IsZero);
        bool negative = a.Negative != b.Negative;
        if (a.Class == FloatClass.Infinite)
        {
            return Infinity(negative);
        }

        if (b.Class == FloatClass.Infinite)
        {
            return Zero(negative);
        }

        if (b.IsZero)
        {
            return Infinity(negative);
        }

        return Round(negative, a.Magnitude * Unit, b.Magnitude);
    }

    private static BigInteger Remainder(BigInteger patternA, Binary64 a, Binary64 b)
    {
        NotNaN(a.Class == FloatClass.NaN || b.Class == FloatClass.NaN);
        NotNaN(a.Class == FloatClass.Infinite || b.IsZero);
        if (b.Class == FloatClass.Infinite)
        {
            return patternA;
        }

        return Round(a.Negative, BigInteger.Remainder(a.Magnitude, b.Magnitude), BigInteger.One);
    }

    private static BigInteger ToWhole(Binary64 a)
    {
        Refusal.Unless(a.Class == FloatClass.Finite, "'fto' of a decimal that is not finite cannot be worked out");
        BigInteger whole = BigInteger.Divide((2 * a.Magnitude) + Unit, 2 * Unit);
        return a.Negative ? -whole : whole;
    }

    private static BigInteger ValueInUnits(Binary64 a) => a.Class switch
    {
        FloatClass.Finite => a.Units,
        FloatClass.Infinite => a.Negative ? -InfinityValue : InfinityValue,
        _ => BigInteger.Zero,
    };
}
