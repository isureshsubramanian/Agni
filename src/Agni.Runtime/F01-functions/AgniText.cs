using System.Globalization;

namespace Agni.Runtime;

public static partial class AgniText
{
    public const int SmallestPlainExponent = -4;

    public const int LargestPlainExponent = 16;

    public static string OfInt(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static long Compare(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        int shorter = Math.Min(first.Length, second.Length);
        for (int i = 0; i < shorter; i++)
        {
            char a = first[i];
            char b = second[i];
            if (a != b)
            {
                return CodePointOrder(a) < CodePointOrder(b) ? -1 : 1;
            }
        }

        return first.Length == second.Length ? 0 : first.Length < second.Length ? -1 : 1;
    }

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

    private static int CodePointOrder(char unit) => unit switch
    {
        >= '\uE000' => unit - 0x800,
        >= '\uD800' => unit + 0x2000,
        _ => unit,
    };
}
