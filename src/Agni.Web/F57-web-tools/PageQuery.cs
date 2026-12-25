using System.Globalization;

namespace Agni.Web;

internal static class PageQuery
{
    public const string After = "after";

    public const string Rows = "rows";

    public const long UsualRows = 50;

    public const long LargestMarker = 9_007_199_254_740_991;

    public const string AfterWanted = "must be a whole number of 0 or more";

    private const string Unread = "{}";

    public static string Text(long most, IReadOnlyList<KeyValuePair<string, string>> query, List<InputProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(problems);
        int before = problems.Count;
        long rows = Math.Min(UsualRows, most);
        long after = 0;
        if (One(query, After, problems) is { } writtenAfter)
        {
            if (Whole(writtenAfter) is { } number && number <= LargestMarker)
            {
                after = number;
            }
            else
            {
                problems.Add(new InputProblem(After, AfterWanted));
            }
        }

        if (One(query, Rows, problems) is { } writtenRows)
        {
            if (Whole(writtenRows) is { } number && number >= 1 && number <= most)
            {
                rows = number;
            }
            else
            {
                problems.Add(new InputProblem(Rows, RowsWanted(most)));
            }
        }

        return problems.Count > before
            ? Unread
            : "{\"after\":" + Number(after) + ",\"rows\":" + Number(rows) + ",\"fetch\":" + Number(rows + 1) + "}";
    }

    public static string RowsWanted(long most) => "must be a whole number from 1 to " + Number(most);

    private static string? One(IReadOnlyList<KeyValuePair<string, string>> query, string name, List<InputProblem> problems)
    {
        string[] given = [.. query.Where(pair => string.Equals(pair.Key, name, StringComparison.Ordinal)).Select(static pair => pair.Value)];
        if (given.Length > 1)
        {
            problems.Add(new InputProblem(name, "is given twice"));
            return null;
        }

        return given.Length == 1 ? given[0] : null;
    }

    private static long? Whole(string text) =>
        text.Length is > 0 and <= 16 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0')
            ? long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture)
            : null;

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
