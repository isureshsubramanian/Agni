using System.Globalization;
using System.Text.Json;

namespace AgniWatch.Reader;

internal sealed record LogRecord(DateTimeOffset Time, EventKind Kind, string Request, string Who, string From,
    string Address, int Status, long Milliseconds, string Detail, string Version, long Times, bool IsGroup, bool Proven)
{
    private static readonly Dictionary<string, EventKind> Known = Events.All.ToDictionary(LogLine.EventCode, StringComparer.Ordinal);
    private static readonly EventKind Strange = new(0, "an event that this version of agniwatch does not know", Weight.Warning);

    public bool IsRequest => Status > 0;

    public static LogRecord? Read(JsonElement line, bool proven)
    {
        if (line.ValueKind != JsonValueKind.Object
            || !DateTimeOffset.TryParse(Text(line, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time))
        {
            return null;
        }

        return new LogRecord(time, Known.GetValueOrDefault(Text(line, "event"), Strange), Text(line, "request"), Text(line, "who"),
            Text(line, "from"), Text(line, "address"), (int)Math.Clamp(Number(line, "status", 0), 0, 999), Math.Max(0, Number(line, "ms", 0)),
            Text(line, "detail"), Text(line, "version"), Math.Clamp(Number(line, "times", 1), 1, 1_000_000_000_000), line.TryGetProperty("times", out _), proven);
    }

    private static string Text(JsonElement line, string name)
    {
        if (!line.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return "";
        }

        try
        {
            return LogText.Show(value.GetString() ?? "");
        }
        catch (InvalidOperationException)
        {
            return "[unreadable]";
        }
    }

    private static long Number(JsonElement line, string name, long missing) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : missing;
}
