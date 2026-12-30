using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Agni.Money;

public enum Rounding { Exact, NearestEven, NearestAwayFromZero }

public enum AmountError
{
    None, InvalidUnit, InvalidText, ExcessPrecision, UnitMismatch, Overflow,
    DivisionByZero, RoundingRequired, InvalidRounding,
}

public sealed class AmountResult
{
    internal AmountResult(Amount value) => Value = value;

    internal AmountResult(AmountError error) => Error = error;

    public Amount? Value { get; }

    public AmountError Error { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool Success => Value is not null;
}

public sealed record Amount
{
    private Amount(string currency, int decimalPlaces, long minorUnits)
    {
        Currency = currency;
        DecimalPlaces = decimalPlaces;
        MinorUnits = minorUnits;
    }

    public string Currency { get; }

    public int DecimalPlaces { get; }

    public long MinorUnits { get; }

    private static bool ValidUnit(string? currency, int decimalPlaces) =>
        currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper) && decimalPlaces is >= 0 and <= 18;

    public static AmountResult FromMinorUnits(string currency, int decimalPlaces, long minorUnits) =>
        ValidUnit(currency, decimalPlaces)
            ? new AmountResult(new Amount(currency, decimalPlaces, minorUnits))
            : new AmountResult(AmountError.InvalidUnit);

    public static AmountResult Parse(string currency, int decimalPlaces, string? text)
    {
        if (!ValidUnit(currency, decimalPlaces))
        {
            return new(AmountError.InvalidUnit);
        }

        if (text is not { Length: > 0 and <= 40 })
        {
            return new(AmountError.InvalidText);
        }

        bool negative = text[0] == '-';
        ReadOnlySpan<char> digits = negative ? text.AsSpan(1) : text.AsSpan();
        int point = digits.IndexOf('.');
        ReadOnlySpan<char> whole = point < 0 ? digits : digits[..point];
        ReadOnlySpan<char> fraction = point < 0 ? [] : digits[(point + 1)..];
        if (whole.IsEmpty || point >= 0 && fraction.IsEmpty
            || whole.ContainsAnyExceptInRange('0', '9') || fraction.ContainsAnyExceptInRange('0', '9'))
        {
            return new(AmountError.InvalidText);
        }

        if (fraction.Length > decimalPlaces)
        {
            return new(AmountError.ExcessPrecision);
        }

        Int128 units = 0;
        foreach (char digit in whole)
        {
            units = units * 10 + (digit - '0');
            if (units > (Int128)long.MaxValue + 1)
            {
                return new(AmountError.Overflow);
            }
        }

        for (int i = 0; i < decimalPlaces; i++)
        {
            units = units * 10 + (i < fraction.Length ? fraction[i] - '0' : 0);
        }

        return Create(currency, decimalPlaces, negative ? -units : units);
    }

    public AmountResult Add(Amount other) => Combine(other, subtract: false);

    public AmountResult Subtract(Amount other) => Combine(other, subtract: true);

    private AmountResult Combine(Amount other, bool subtract)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Currency != other.Currency || DecimalPlaces != other.DecimalPlaces)
        {
            return new(AmountError.UnitMismatch);
        }

        Int128 left = MinorUnits;
        return Create(Currency, DecimalPlaces, subtract ? left - other.MinorUnits : left + other.MinorUnits);
    }

    public AmountResult Scale(long numerator, long denominator, Rounding rounding)
    {
        if (denominator == 0)
        {
            return new(AmountError.DivisionByZero);
        }

        if (!Enum.IsDefined(rounding))
        {
            return new(AmountError.InvalidRounding);
        }

        Int128 product = (Int128)MinorUnits * numerator;
        Int128 divisor = denominator;
        if (divisor < 0)
        {
            product = -product;
            divisor = -divisor;
        }

        (Int128 quotient, Int128 remainder) = Int128.DivRem(product, divisor);
        if (remainder != 0)
        {
            if (rounding == Rounding.Exact)
            {
                return new(AmountError.RoundingRequired);
            }

            Int128 twice = Int128.Abs(remainder) * 2;
            if (twice > divisor || twice == divisor && (rounding == Rounding.NearestAwayFromZero || Int128.IsOddInteger(quotient)))
            {
                quotient += Int128.Sign(product);
            }
        }

        return Create(Currency, DecimalPlaces, quotient);
    }

    private static AmountResult Create(string currency, int decimalPlaces, Int128 value) =>
        value < long.MinValue || value > long.MaxValue
            ? new AmountResult(AmountError.Overflow)
            : new AmountResult(new Amount(currency, decimalPlaces, (long)value));

    public string ToDecimalString()
    {
        string format = "D" + (DecimalPlaces + 1).ToString(CultureInfo.InvariantCulture);
        string digits = MinorUnits.ToString(format, CultureInfo.InvariantCulture);
        return DecimalPlaces == 0 ? digits : digits.Insert(digits.Length - DecimalPlaces, ".");
    }

    public override string ToString() => Currency + " " + ToDecimalString();
}
