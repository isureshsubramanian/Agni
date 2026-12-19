using System.Globalization;

namespace Agni.Core;

public static class CoreText
{
    public const int SmallestPlainExponent = -4;

    public const int LargestPlainExponent = 16;

    public static string OfInt(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string OfBool(bool value) => value ? "true" : "false";

    public static string OfByte(byte value) => value.ToString(CultureInfo.InvariantCulture);

    public static string OfFloat(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "Infinity" : "-Infinity";
        }

        string shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        string sign = double.IsNegative(value) ? "-" : string.Empty;
        int e = shortest.IndexOf('E', StringComparison.Ordinal);
        string mantissa = e < 0 ? shortest : shortest[..e];
        int exponent = e < 0 ? 0 : int.Parse(shortest[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        int point = mantissa.IndexOf('.', StringComparison.Ordinal);
        string digits = point < 0 ? mantissa : mantissa.Remove(point, 1);
        int pointAt = (point < 0 ? mantissa.Length : point) + exponent;
        int leadingZeros = digits.Length - digits.TrimStart('0').Length;
        if (leadingZeros == digits.Length)
        {
            return sign + "0.0";
        }

        digits = digits.TrimStart('0').TrimEnd('0');
        pointAt -= leadingZeros;
        int scientific = pointAt - 1;
        if (scientific < SmallestPlainExponent || scientific > LargestPlainExponent)
        {
            string tail = digits.Length > 1 ? digits[1..] : "0";
            return sign + digits[0] + "." + tail + "e" + scientific.ToString(CultureInfo.InvariantCulture);
        }

        if (pointAt <= 0)
        {
            return sign + "0." + new string('0', -pointAt) + digits;
        }

        if (pointAt >= digits.Length)
        {
            return sign + digits + new string('0', pointAt - digits.Length) + ".0";
        }

        return sign + digits[..pointAt] + "." + digits[pointAt..];
    }

    public static string Of(object value, CoreType type)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            CoreTypeKind.IntType => OfInt((long)value),
            CoreTypeKind.FloatType => OfFloat((double)value),
            CoreTypeKind.Bool => OfBool((bool)value),
            CoreTypeKind.Byte => OfByte((byte)value),
            CoreTypeKind.Text => (string)value,
            _ => throw new ArgumentException($"A {type} value cannot be turned into text.", nameof(type)),
        };
    }
}
