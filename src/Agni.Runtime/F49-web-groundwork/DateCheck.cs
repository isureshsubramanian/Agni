namespace Agni.Runtime;

internal static class DateCheck
{
    private const int DateLength = 10;

    private const int MomentLength = 20;

    public static string? DateProblem(string text)
    {
        if (text.Length != DateLength || text[4] != '-' || text[7] != '-')
        {
            return "it is not written as YYYY-MM-DD";
        }

        return DayProblem(text);
    }

    public static string? MomentProblem(string text)
    {
        if (text.Length != MomentLength || text[4] != '-' || text[7] != '-' || text[10] != 'T' || text[13] != ':' || text[16] != ':' || text[19] != 'Z')
        {
            return "it is not written as YYYY-MM-DDTHH:MM:SSZ, in whole seconds of world time";
        }

        if (DayProblem(text[..DateLength]) is { } day)
        {
            return day;
        }

        if (Number(text, 11, 2) is not { } hour || Number(text, 14, 2) is not { } minute || Number(text, 17, 2) is not { } second)
        {
            return "the time holds something other than digits";
        }

        return hour > 23 || minute > 59 || second > 59 ? "the time of day does not exist" : null;
    }

    public static string DateOf(DateTime value) =>
        value.ToString("yyyy'-'MM'-'dd", System.Globalization.CultureInfo.InvariantCulture);

    public static string MomentOf(DateTime value) =>
        value.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static string? DayProblem(string text)
    {
        if (Number(text, 0, 4) is not { } year || Number(text, 5, 2) is not { } month || Number(text, 8, 2) is not { } day)
        {
            return "the date holds something other than digits";
        }

        if (year < 1)
        {
            return "the year 0000 does not exist";
        }

        if (month is < 1 or > 12)
        {
            return "the month must be from 01 to 12";
        }

        return day < 1 || day > DateTime.DaysInMonth(year, month) ? "this day does not exist in that month" : null;
    }

    private static int? Number(string text, int start, int length)
    {
        int value = 0;
        for (int i = start; i < start + length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                return null;
            }

            value = (value * 10) + (text[i] - '0');
        }

        return value;
    }
}
