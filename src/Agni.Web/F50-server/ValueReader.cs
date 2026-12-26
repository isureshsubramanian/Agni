using System.Globalization;

namespace Agni.Web;

internal static class ValueReader
{
    public static object? Read(ValueShape shape, string text, string place, List<InputProblem> problems)
    {
        if (shape.Cases is not null)
        {
            return shape.Cases.Contains(text, StringComparer.Ordinal) ? text : Bad(problems, place, "is not one of the choices");
        }

        return shape.Kind switch
        {
            ValueKind.WholeNumber => ReadInt(shape, text, place, problems),
            ValueKind.Number => ReadFloat(text, place, problems),
            ValueKind.Bool => text is "true" or "false" ? string.Equals(text, "true", StringComparison.Ordinal) : Bad(problems, place, "must be true or false"),
            ValueKind.Date => IsDay(text) ? text : Bad(problems, place, "must be a day such as 2027-03-01"),
            ValueKind.Moment => IsMoment(text) ? text : Bad(problems, place, "must be a moment such as 2027-03-01T10:30:00Z"),
            ValueKind.Email => IsEmail(text) ? text : Bad(problems, place, "must be an email address"),
            _ => ReadText(shape, text, place, problems),
        };
    }

    public static object? InRange(ValueShape shape, long number, string place, List<InputProblem> problems)
    {
        if (number >= shape.Min && number <= shape.Max)
        {
            return number;
        }

        return Bad(problems, place, "must be from " + shape.Min.ToString(CultureInfo.InvariantCulture) + " to " + shape.Max.ToString(CultureInfo.InvariantCulture));
    }

    public static object? Bad(List<InputProblem> problems, string place, string message)
    {
        problems.Add(new InputProblem(place, message));
        return null;
    }

    private static object? ReadInt(ValueShape shape, string text, string place, List<InputProblem> problems)
    {
        string digits = text.StartsWith('-') ? text[1..] : text;
        bool plain = text.Length is > 0 and <= 20 && digits.Length > 0 && digits.All(char.IsAsciiDigit) && !(digits.Length > 1 && digits[0] == '0') && text != "-0";
        if (!plain || !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
        {
            return Bad(problems, place, "must be a whole number");
        }

        object? fits = InRange(shape, number, place, problems);
        return fits is null || number is >= -PageQuery.LargestMarker and <= PageQuery.LargestMarker ? fits : Bad(problems, place, "must be from -9007199254740991 to 9007199254740991");
    }

    private static object? ReadFloat(string text, string place, List<InputProblem> problems)
    {
        bool read = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
        return read && double.IsFinite(number) && !text.Any(char.IsWhiteSpace) ? number : Bad(problems, place, "must be a number");
    }

    private static object? ReadText(ValueShape shape, string text, string place, List<InputProblem> problems)
    {
        long least = Math.Max(0, shape.Min);
        int length = text.EnumerateRunes().Count();
        if (length < least || length > shape.Max)
        {
            return Bad(problems, place, "must have " + least.ToString(CultureInfo.InvariantCulture) + " to " + shape.Max.ToString(CultureInfo.InvariantCulture) + " letters");
        }

        return text;
    }

    private static bool IsDay(string text) =>
        text.Length == 10 && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsMoment(string text) =>
        text.Length == 20 && !string.Equals(text[11..13], "24", StringComparison.Ordinal)
        && DateTime.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsEmail(string text)
    {
        int at = text.IndexOf('@', StringComparison.Ordinal);
        return text.Length <= 254 && at is > 0 and <= 64 && at == text.LastIndexOf('@')
            && text[(at + 1)..].Contains('.', StringComparison.Ordinal)
            && text.All(static letter => letter is > ' ' and < (char)127 and not (',' or ';' or '<' or '>' or '"' or '(' or ')' or '[' or ']' or '\\' or ':'));
    }
}
