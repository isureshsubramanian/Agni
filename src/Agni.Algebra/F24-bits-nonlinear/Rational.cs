using System.Globalization;
using System.Numerics;

namespace Agni.Algebra;

public sealed class Rational : IEquatable<Rational>, IComparable<Rational>
{
    private Rational(BigInteger numerator, BigInteger denominator)
    {
        Numerator = numerator;
        Denominator = denominator;
    }

    public static Rational Zero { get; } = new(BigInteger.Zero, BigInteger.One);

    public static Rational One { get; } = new(BigInteger.One, BigInteger.One);

    public static Rational MinusOne { get; } = new(BigInteger.MinusOne, BigInteger.One);

    public BigInteger Numerator { get; }

    public BigInteger Denominator { get; }

    public int Sign => Numerator.Sign;

    public bool IsZero => Numerator.IsZero;

    public bool IsInteger => Denominator.IsOne;

    public static Rational Create(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero)
        {
            throw new DivideByZeroException("A fraction cannot have the denominator 0.");
        }

        if (numerator.IsZero)
        {
            return Zero;
        }

        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }

        BigInteger divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
        if (!divisor.IsOne)
        {
            numerator /= divisor;
            denominator /= divisor;
        }

        return new Rational(numerator, denominator);
    }

    public static Rational FromInteger(BigInteger value) => value.IsZero ? Zero : new Rational(value, BigInteger.One);

    public static Rational Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        int slash = trimmed.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
        {
            return FromInteger(ParseInteger(trimmed, text));
        }

        return Create(ParseInteger(trimmed[..slash].Trim(), text), ParseInteger(trimmed[(slash + 1)..].Trim(), text));
    }

    public static Rational operator +(Rational left, Rational right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Denominator == right.Denominator)
        {
            return Create(left.Numerator + right.Numerator, left.Denominator);
        }

        return Create((left.Numerator * right.Denominator) + (right.Numerator * left.Denominator), left.Denominator * right.Denominator);
    }

    public static Rational operator -(Rational left, Rational right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return left + (-right);
    }

    public static Rational operator -(Rational value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.IsZero ? Zero : new Rational(-value.Numerator, value.Denominator);
    }

    public static Rational operator *(Rational left, Rational right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return Create(left.Numerator * right.Numerator, left.Denominator * right.Denominator);
    }

    public static Rational operator /(Rational left, Rational right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (right.IsZero)
        {
            throw new DivideByZeroException("Division of a fraction by 0.");
        }

        return Create(left.Numerator * right.Denominator, left.Denominator * right.Numerator);
    }

    public static bool operator ==(Rational? left, Rational? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(Rational? left, Rational? right) => !(left == right);

    public static bool operator <(Rational left, Rational right) => Compare(left, right) < 0;

    public static bool operator >(Rational left, Rational right) => Compare(left, right) > 0;

    public static bool operator <=(Rational left, Rational right) => Compare(left, right) <= 0;

    public static bool operator >=(Rational left, Rational right) => Compare(left, right) >= 0;

    public static Rational Add(Rational left, Rational right) => left + right;

    public static Rational Subtract(Rational left, Rational right) => left - right;

    public static Rational Multiply(Rational left, Rational right) => left * right;

    public static Rational Divide(Rational left, Rational right) => left / right;

    public static Rational Negate(Rational value) => -value;

    public Rational Abs() => Sign < 0 ? -this : this;

    public Rational Inverse() => One / this;

    public BigInteger Floor() => BigInteger.Divide(Numerator - (Numerator.Sign < 0 ? Denominator - BigInteger.One : BigInteger.Zero), Denominator);

    public BigInteger Ceiling() => -(-this).Floor();

    public int CompareTo(Rational? other) => other is null ? 1 : Compare(this, other);

    public bool Equals(Rational? other) =>
        other is not null && Numerator == other.Numerator && Denominator == other.Denominator;

    public override bool Equals(object? obj) => obj is Rational other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Numerator, Denominator);

    public override string ToString() =>
        IsInteger
            ? Numerator.ToString(CultureInfo.InvariantCulture)
            : Numerator.ToString(CultureInfo.InvariantCulture) + "/" + Denominator.ToString(CultureInfo.InvariantCulture);

    private static int Compare(Rational left, Rational right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return (left.Numerator * right.Denominator).CompareTo(right.Numerator * left.Denominator);
    }

    private static BigInteger ParseInteger(string part, string whole)
    {
        bool digits = part.Length > 0;
        for (int i = 0; i < part.Length; i++)
        {
            char c = part[i];
            if (!(char.IsAsciiDigit(c) || (i == 0 && part.Length > 1 && (c == '-' || c == '+'))))
            {
                digits = false;
            }
        }

        if (!digits)
        {
            throw new FormatException($"'{whole}' is not a fraction such as 3, -7 or 22/7.");
        }

        return BigInteger.Parse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }
}
