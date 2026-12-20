using System.Numerics;

namespace Agni.Kernel.Second;

internal static class DecimalValues
{
    internal const long MinPattern = long.MinValue;
    internal const long MaxPattern = long.MaxValue;
    internal const long PositiveInfinity = 9218868437227405312;
    internal const long NegativeInfinity = -4503599627370496;
    internal static readonly BigInteger Unit = BigInteger.One << 1074;
    internal static readonly BigInteger InfinityValue = BigInteger.One << 2098;
    internal static readonly BigInteger Overflow = InfinityValue - (BigInteger.One << 2044);
    internal static readonly BigInteger MaxFiniteValue = InfinityValue - (BigInteger.One << 2045);
    private static readonly BigInteger FractionBase = BigInteger.One << 52;

    private readonly record struct Pattern(BigInteger Bits)
    {
        internal bool Negative => Bits.Sign < 0;
        private BigInteger MagnitudeBits => Negative ? Bits - MinPattern : Bits;
        internal bool IsZero => Bits.IsZero || Bits == MinPattern;
        internal bool IsInfinite => Bits == PositiveInfinity || Bits == NegativeInfinity;
        internal bool IsNaN => MagnitudeBits > PositiveInfinity;

        internal BigInteger Magnitude
        {
            get
            {
                BigInteger exponent = BigInteger.DivRem(MagnitudeBits, FractionBase, out BigInteger fraction);
                return exponent.IsZero ? fraction : (FractionBase + fraction) << ((int)exponent - 1);
            }
        }

        internal BigInteger Value => IsNaN ? BigInteger.Zero : Signed(Negative, IsInfinite ? InfinityValue : Magnitude);
    }

    private static BigInteger Nearest(bool negative, BigInteger numerator, BigInteger denominator)
    {
        int shift = 0;
        if (numerator >= (denominator << 53))
        {
            int exponent = (int)(numerator.GetBitLength() - denominator.GetBitLength());
            if (numerator < (denominator << exponent))
            {
                exponent--;
            }
            shift = exponent - 52;
        }

        BigInteger spacing = denominator << shift;
        BigInteger rounded = BigInteger.DivRem(numerator, spacing, out BigInteger remainder);
        int half = (remainder << 1).CompareTo(spacing);
        if (half > 0 || (half == 0 && !rounded.IsEven))
        {
            rounded++;
        }

        BigInteger magnitude = rounded << shift;
        if (magnitude >= InfinityValue)
        {
            return EncodeSign(negative, PositiveInfinity);
        }
        if (magnitude < FractionBase)
        {
            return EncodeSign(negative, magnitude);
        }

        int topBit = (int)magnitude.GetBitLength() - 1;
        BigInteger fraction = (magnitude >> (topBit - 52)) - FractionBase;
        return EncodeSign(negative, (topBit - 51) * FractionBase + fraction);
    }

    private static BigInteger EncodeSign(bool negative, BigInteger bits) => negative ? bits + MinPattern : bits;
    private static BigInteger Signed(bool negative, BigInteger magnitude) => negative ? -magnitude : magnitude;

    internal static BigInteger Evaluate(string head, BigInteger left, BigInteger right)
    {
        if (head == "ffrom")
        {
            return Nearest(left.Sign < 0, BigInteger.Abs(left) * Unit, BigInteger.One);
        }

        Reader.Require(left >= MinPattern && left <= MaxPattern, "Decimal pattern is out of range.");
        Pattern a = new(left);
        if (head == "fval")
        {
            return a.Value;
        }
        if (head == "fto")
        {
            Reader.Require(!a.IsInfinite && !a.IsNaN, "Nonfinite decimal cannot be converted to an integer.");
            return Signed(a.Negative, (2 * a.Magnitude + Unit) / (2 * Unit));
        }

        Reader.Require(right >= MinPattern && right <= MaxPattern, "Decimal pattern is out of range.");
        Pattern b = new(head == "fsub" ? right ^ MinPattern : right);
        Reader.Require(!a.IsNaN && !b.IsNaN, "Decimal result has no named NaN pattern.");
        bool negative = a.Negative != b.Negative;
        switch (head)
        {
            case "fadd":
            case "fsub":
                Reader.Require(!(a.IsInfinite && b.IsInfinite && negative), "Decimal sum is NaN.");
                if (a.IsInfinite || b.IsInfinite)
                {
                    return a.IsInfinite ? a.Bits : b.Bits;
                }
                BigInteger sum = a.Value + b.Value;
                return Nearest(sum.Sign < 0 || (a.Bits == MinPattern && b.Bits == MinPattern),
                    BigInteger.Abs(sum), BigInteger.One);
            case "fmul":
                Reader.Require(!((a.IsInfinite && b.IsZero) || (a.IsZero && b.IsInfinite)), "Decimal product is NaN.");
                return a.IsInfinite || b.IsInfinite
                    ? EncodeSign(negative, PositiveInfinity)
                    : Nearest(negative, a.Magnitude * b.Magnitude, Unit);
            case "fdiv":
                Reader.Require(!((a.IsInfinite && b.IsInfinite) || (a.IsZero && b.IsZero)), "Decimal quotient is NaN.");
                if (a.IsInfinite || b.IsZero)
                {
                    return EncodeSign(negative, PositiveInfinity);
                }
                return b.IsInfinite
                    ? EncodeSign(negative, BigInteger.Zero)
                    : Nearest(negative, a.Magnitude * Unit, b.Magnitude);
            case "frem":
                Reader.Require(!a.IsInfinite && !b.IsZero, "Decimal remainder is NaN.");
                return b.IsInfinite ? a.Bits : Nearest(a.Negative, a.Magnitude % b.Magnitude, BigInteger.One);
            default:
                throw new InvalidProofException("Unknown decimal head.");
        }
    }
}
