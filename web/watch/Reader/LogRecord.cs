using System.Globalization;
using System.Text.Json;

namespace AgniWatch.Reader;

internal sealed record LogRecord(DateTimeOffset Time, EventKind Kind, string Request, string Who, string From,
    string Address, int Status, long Milliseconds, string Detail, string Version, long Times, bool IsGroup, long Lost, bool Proven)
{
    private static readonly Dictionary<string, EventKind> Known = Events.All.ToDictionary(LogLine.EventCode, StringComparer.Ordinal);
    private static readonly EventKind Strange = new(0, "an event that this version of agniwatch does not know", Weight.Warning);

    public bool IsRequest => Status > 0;

    public bool IsSince(DateTimeOffset since) => Time >= since || IsGroup && Time + Repeats.Window > since;

    public static LogRecord? Read(JsonElement line, bool proven)
    {
        if (line.ValueKind != JsonValueKind.Object
            || !DateTimeOffset.TryParse(Text(line, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time))
        {
            return null;
        }

        EventKind kind = Known.GetValueOrDefault(Text(line, "event"), Strange);
        long written = Math.Clamp(Number(line, "times", 1), 0, 1_000_000_000_000);
        bool resumed = kind == Events.LogResumed;
        return new LogRecord(time, kind, Text(line, "request"), Text(line, "who"),
            Text(line, "from"), Text(line, "address"), (int)Math.Clamp(Number(line, "status", 0), 0, 999), Math.Max(0, Number(line, "ms", 0)),
            Text(line, "detail"), Text(line, "version"), resumed ? 1 : Math.Max(1, written), !resumed && line.TryGetProperty("times", out _), resumed ? written : 0, proven);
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
