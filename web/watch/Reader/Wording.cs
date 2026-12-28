using System.Globalization;

namespace AgniWatch.Reader;

internal sealed record Wording(TimeZoneInfo Zone, bool World)
{
    public const string NoneSeen = "not known for certain, none was seen";

    public const string TimeForm = "yyyy-MM-dd HH:mm:ss";

    public string Time(DateTimeOffset time)
    {
        if (World)
        {
            return time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        DateTimeOffset local = TimeZoneInfo.ConvertTime(time, Zone);
        return local.ToString(Zone.IsAmbiguousTime(local.DateTime) ? TimeForm + " '(UTC'zzz')'" : TimeForm, CultureInfo.InvariantCulture);
    }

    public string Span(LogState state) => state.First is { } first && state.Last is { } last
        ? $"from {Time(first)} to {Time(last)}"
        : "empty";

    public static string Who(string who) => who.Length == 0 ? "not signed in" : who;

    public static string Address(LogRecord record) =>
        record.Address.Length > 0 ? record.Address
        : record.Kind == Events.NoSuchAddress ? "(an unknown address, not kept on purpose)"
        : "";

    public static string Event(EventKind kind) => char.ToUpperInvariant(kind.Meaning[0]) + kind.Meaning[1..];

    public static AnswerPart Facts(string heading, params (string Name, AnswerCell Value)[] facts) =>
        new(heading, ["", ""], [.. facts.Where(static fact => fact.Value.Text.Length > 0).Select(static fact => (IReadOnlyList<AnswerCell>)[new AnswerCell(fact.Name), fact.Value])]);

    public static AnswerCell Cell(long number) => new(number.ToString(CultureInfo.InvariantCulture));

    public static AnswerCell Foreign(string text) => new(text, Foreign: true);
}
