using System.Globalization;
using System.Numerics;

namespace Agni.Cli;

internal sealed record PackageVersionRange(string? Lower, bool IncludeLower, string? Upper, bool IncludeUpper)
{
    public static PackageVersionRange Read(string text)
    {
        text = text.Trim();
        if (text == "*")
        {
            return new(null, false, null, false);
        }

        if (!text.StartsWith('(') && !text.StartsWith('['))
        {
            Compare(text, text);
            return new(text, true, null, false);
        }

        if (text.Length < 3 || text[^1] is not (')' or ']'))
        {
            throw new FormatException($"Invalid NuGet range '{text}'.");
        }

        string[] bounds = text[1..^1].Split(',', StringSplitOptions.TrimEntries);
        if (bounds is [string exact] && text[0] == '[' && text[^1] == ']')
        {
            Compare(exact, exact);
            return new(exact, true, exact, true);
        }

        if (bounds is not [string lower, string upper])
        {
            throw new FormatException($"Invalid NuGet range '{text}'.");
        }

        foreach (string bound in bounds.Where(static bound => bound.Length > 0))
        {
            Compare(bound, bound);
        }

        return new(lower.Length == 0 ? null : lower, text[0] == '[', upper.Length == 0 ? null : upper, text[^1] == ']');
    }

    public bool Contains(string version)
    {
        int lower = Lower is null ? 1 : Compare(version, Lower);
        int upper = Upper is null ? -1 : Compare(version, Upper);
        return (lower > 0 || (IncludeLower && lower == 0)) && (upper < 0 || (IncludeUpper && upper == 0));
    }

    public static int Compare(string left, string right)
    {
        (int[] leftNumbers, string[] leftLabels) = Parts(left);
        (int[] rightNumbers, string[] rightLabels) = Parts(right);
        for (int index = 0; index < 4; index++)
        {
            int order = leftNumbers.ElementAtOrDefault(index).CompareTo(rightNumbers.ElementAtOrDefault(index));
            if (order != 0)
            {
                return order;
            }
        }

        if (leftLabels.Length == 0 || rightLabels.Length == 0)
        {
            return (leftLabels.Length == 0).CompareTo(rightLabels.Length == 0);
        }

        for (int index = 0; index < Math.Min(leftLabels.Length, rightLabels.Length); index++)
        {
            string leftLabel = leftLabels[index];
            string rightLabel = rightLabels[index];
            bool leftNumeric = BigInteger.TryParse(leftLabel, NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger leftNumber);
            bool rightNumeric = BigInteger.TryParse(rightLabel, NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger rightNumber);
            int order = leftNumeric && rightNumeric ? leftNumber.CompareTo(rightNumber)
                : leftNumeric != rightNumeric ? rightNumeric.CompareTo(leftNumeric)
                : StringComparer.OrdinalIgnoreCase.Compare(leftLabel, rightLabel);
            if (order != 0)
            {
                return order;
            }
        }

        return leftLabels.Length.CompareTo(rightLabels.Length);
    }

    private static (int[] Numbers, string[] Labels) Parts(string version)
    {
        string[] split = version.Split('+', 2)[0].Split('-', 2);
        string[] numbers = split[0].Split('.');
        string[] labels = split.Length == 1 ? [] : split[1].Split('.');
        if (numbers.Length > 4 || numbers.Any(static number => number.Length == 0 || !number.All(char.IsAsciiDigit))
            || labels.Any(static label => label.Length == 0 || !label.All(static character => char.IsAsciiLetterOrDigit(character) || character == '-')))
        {
            throw new FormatException($"Invalid NuGet version '{version}'.");
        }

        return ([.. numbers.Select(static number => int.Parse(number, CultureInfo.InvariantCulture))], labels);
    }
}
