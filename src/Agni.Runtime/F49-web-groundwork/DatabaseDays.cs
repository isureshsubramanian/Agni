namespace Agni.Runtime;

public static class DatabaseDays
{
    public static bool Holds(string type) => type is WebValueChecks.Date or WebValueChecks.Moment;

    public static string Read(object value, string type) => (value, type) switch
    {
        (string text, _) when Holds(type) && WebValueChecks.Fits(text, type) => text,
        (DateOnly day, WebValueChecks.Date) => day.ToString("yyyy'-'MM'-'dd", System.Globalization.CultureInfo.InvariantCulture),
        (DateTime day, WebValueChecks.Date) when day.TimeOfDay == TimeSpan.Zero => DateCheck.DateOf(day),
        (DateTime moment, WebValueChecks.Moment) when moment.Kind == DateTimeKind.Utc && moment.Ticks % TimeSpan.TicksPerSecond == 0 => DateCheck.MomentOf(moment),
        (DateTimeOffset moment, WebValueChecks.Moment) when moment.UtcTicks % TimeSpan.TicksPerSecond == 0 => DateCheck.MomentOf(moment.UtcDateTime),
        _ => throw new InvalidCastException("The database value is not a " + type + "."),
    };
}
