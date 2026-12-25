using System.Globalization;
using Agni.Semantics;

namespace Agni.Core;

internal static class JsonRuleMessage
{
    private const string Value = "value";
    private const string Length = "value.length";

    public static string For(RangeTypeSymbol rule)
    {
        string text = string.Join(' ', rule.RuleText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string unit = rule.Base.Plain.Kind == TypeKind.Text ? "character" : "item";
        var bounds = new List<(string Subject, string Sign, string Number)>();
        foreach (string part in text.Split(" and "))
        {
            if (part.Split(' ') is not [var subject, var sign, var number] || subject is not (Value or Length)
                || sign is not (">=" or "<=" or ">" or "<" or "==") || !IsNumber(number = number.Replace("_", string.Empty, StringComparison.Ordinal)))
            {
                return "must follow the rule '" + text + "'";
            }

            bounds.Add((subject, sign, number));
        }

        if (bounds is [{ Sign: ">=" } low, { Sign: "<=" } high] && low.Subject == high.Subject)
        {
            return low.Subject == Value
                ? $"must be from {low.Number} to {high.Number}"
                : $"must have from {low.Number} to {Counted(high.Number, unit)}";
        }

        return "must " + string.Join(" and ", bounds.Select(b => b.Subject == Value ? "be " + Bound(b.Sign, b.Number) : "have " + LengthBound(b.Sign, b.Number, unit)));
    }

    private static bool IsNumber(string written) =>
        double.TryParse(written, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    private static string Counted(string number, string unit) => number + " " + unit + (number == "1" ? string.Empty : "s");

    private static string Bound(string sign, string number) => sign switch
    {
        ">=" => number + " or more",
        "<=" => number + " or less",
        ">" => "more than " + number,
        "<" => "less than " + number,
        _ => number,
    };

    private static string LengthBound(string sign, string number, string unit) => sign switch
    {
        ">=" => "at least " + Counted(number, unit),
        "<=" => "at most " + Counted(number, unit),
        ">" => "more than " + Counted(number, unit),
        "<" => "fewer than " + Counted(number, unit),
        _ => "exactly " + Counted(number, unit),
    };
}
