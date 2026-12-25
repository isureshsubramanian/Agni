namespace Agni.Runtime;

public static class WebValueChecks
{
    public const string Email = "Email";

    public const string Date = "Date";

    public const string Moment = "Moment";

    public const string FilePath = "FilePath";

    public const string HeaderValue = "HeaderValue";

    public const string SitePath = "SitePath";

    public const string WebAddress = "WebAddress";

    public static IReadOnlyList<string> Kinds { get; } = [Email, Date, Moment, FilePath, HeaderValue, SitePath, WebAddress];

    public static bool Fits(string text, string kind) => Problem(kind, text) is null;

    public static string? Problem(string kind, string text)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(text);
        if (BreaksEveryValue(text) is { } broken)
        {
            return broken;
        }

        return kind switch
        {
            Email => EmailCheck.Problem(text),
            Date => DateCheck.DateProblem(text),
            Moment => DateCheck.MomentProblem(text),
            FilePath => FilePathCheck.Problem(text),
            HeaderValue => HeaderValueCheck.Problem(text),
            SitePath => SitePathCheck.Problem(text),
            WebAddress => WebAddressCheck.Problem(text),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This is not a checked value type."),
        };
    }

    public static string Wanted(string kind) => kind switch
    {
        Email => "an email address such as name@example.com",
        Date => "a real day written as YYYY-MM-DD, such as 2026-12-25",
        Moment => "a world time written as YYYY-MM-DDTHH:MM:SSZ, such as 2026-12-25T10:30:00Z",
        FilePath => "a path below one folder, such as reports/2026/march.txt",
        HeaderValue => "a header value of visible characters, spaces and tabs",
        SitePath => "a path inside this site, such as /orders/12",
        WebAddress => "an outside https address, such as https://example.com/page",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This is not a checked value type."),
    };

    public static string FailureText(string kind, string text) =>
        "the text is not " + Wanted(kind) + ": " + (Problem(kind, text) ?? "it does not fit");

    public static string Now() =>
        DateTime.UtcNow.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static string? BreaksEveryValue(string text)
    {
        foreach (char letter in text)
        {
            if (letter is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                return "it holds a line break";
            }

            if (letter == '\0')
            {
                return "it holds a null character";
            }
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return "it holds a damaged character";
            }
        }

        return null;
    }
}
