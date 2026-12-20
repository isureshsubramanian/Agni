using System.Numerics;

namespace Agni.Algebra;

public enum Binary64Class
{
    PositiveZero,
    NegativeZero,
    Subnormal,
    Normal,
    PositiveInfinity,
    NegativeInfinity,
    NaN,
}

public readonly record struct Binary64(ulong Bits)
{
    private const ulong SignMask = 1UL << 63;
    private const ulong HiddenBit = 1UL << 52;
    private const ulong FractionMask = HiddenBit - 1;
    private const ulong InfinityBits = 0x7ff0000000000000UL;

    public bool IsNegative => (Bits & SignMask) != 0;

    public int BiasedExponent => (int)((Bits >> 52) & 0x7ff);

    public int Exponent => Math.Max(1, BiasedExponent) - 1075;

    public ulong Fraction => Bits & FractionMask;

    public ulong Significand => Class == Binary64Class.Normal ? Fraction | HiddenBit : Fraction;

    public Binary64Class Class => BiasedExponent switch
    {
        0 when Fraction == 0 => IsNegative ? Binary64Class.NegativeZero : Binary64Class.PositiveZero,
        0 => Binary64Class.Subnormal,
        0x7ff when Fraction != 0 => Binary64Class.NaN,
        0x7ff => IsNegative ? Binary64Class.NegativeInfinity : Binary64Class.PositiveInfinity,
        _ => Binary64Class.Normal,
    };

    public static Binary64 FromDouble(double value) => new(BitConverter.DoubleToUInt64Bits(value));

    public double ToDouble() => BitConverter.UInt64BitsToDouble(Bits);

    public Rational? ToRational()
    {
        if (BiasedExponent == 0x7ff)
        {
            return null;
        }

        BigInteger significand = IsNegative ? -(BigInteger)Significand : Significand;
        return Exponent >= 0
            ? Rational.FromInteger(significand << Exponent)
            : Rational.Create(significand, BigInteger.One << -Exponent);
    }

    public Binary64 NextUp() => Class switch
    {
        Binary64Class.NaN or Binary64Class.PositiveInfinity => this,
        Binary64Class.PositiveZero or Binary64Class.NegativeZero => new(1),
        _ => new(IsNegative ? Bits - 1 : Bits + 1),
    };

    public Binary64 NextDown() => Class switch
    {
        Binary64Class.NaN or Binary64Class.NegativeInfinity => this,
        Binary64Class.PositiveZero or Binary64Class.NegativeZero => new(SignMask | 1),
        _ => new(IsNegative ? Bits + 1 : Bits - 1),
    };

    public static Binary64 RoundNearest(Rational value, bool negativeZero = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        ulong sign = value.Sign < 0 || (value.IsZero && negativeZero) ? SignMask : 0;
        if (value.IsZero)
        {
            return new(sign);
        }

        BigInteger numerator = BigInteger.Abs(value.Numerator);
        BigInteger denominator = value.Denominator;
        long lengthDifference = numerator.GetBitLength() - denominator.GetBitLength();
        if (lengthDifference > 1024)
        {
            return new(sign | InfinityBits);
        }

        if (lengthDifference < -1075)
        {
            return new(sign);
        }

        int exponent = (int)lengthDifference;
        bool belowPower = exponent >= 0
            ? numerator < (denominator << exponent)
            : (numerator << -exponent) < denominator;
        if (belowPower)
        {
            exponent--;
        }

        if (exponent > 1023)
        {
            return new(sign | InfinityBits);
        }

        exponent = Math.Max(exponent, -1022);
        int shift = 52 - exponent;
        if (shift >= 0)
        {
            numerator <<= shift;
        }
        else
        {
            denominator <<= -shift;
        }

        BigInteger significand = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
        int midpoint = (remainder << 1).CompareTo(denominator);
        if (midpoint > 0 || (midpoint == 0 && !significand.IsEven))
        {
            significand++;
        }

        ulong magnitude = (ulong)significand;
        if (magnitude < HiddenBit)
        {
            return new(sign | magnitude);
        }

        ulong exponentBits = (ulong)(exponent + 1023) << 52;
        return new(sign | (exponentBits + magnitude - HiddenBit));
    }

    public static Binary64 RoundDown(Rational value)
    {
        Binary64 nearest = RoundNearest(value);
        return nearest.Class == Binary64Class.PositiveInfinity || (nearest.ToRational() is { } finite && finite > value)
            ? nearest.NextDown()
            : nearest;
    }

    public static Binary64 RoundUp(Rational value)
    {
        Binary64 nearest = RoundNearest(value);
        return nearest.Class == Binary64Class.NegativeInfinity || (nearest.ToRational() is { } finite && finite < value)
            ? nearest.NextUp()
            : nearest;
    }
}
