using System.Text.Json;

namespace AgniWatch;

public sealed class LastRun
{
    private static readonly string Started = LogLine.EventCode(Events.Started);
    private static readonly string[] Ends = [LogLine.EventCode(Events.Stopped), LogLine.EventCode(Events.AskedToStop), LogLine.EventCode(Events.Crashed)];
    private static readonly string StartRefused = LogLine.EventCode(Events.StartRefused);
    private static readonly string[] OwnOfTheLog = [.. Events.All.Where(static one => one.Number is >= 902 and <= 908).Select(LogLine.EventCode)];
    private bool running;

    public bool IsKnown { get; private set; }

    public bool EndedSuddenly => running;

    public DateTimeOffset? LastSign { get; private set; }

    internal void ContinueFrom(LastRun older)
    {
        running = older.running;
        IsKnown = older.IsKnown;
        LastSign ??= older.LastSign;
    }

    internal void Take(JsonElement line, bool proven)
    {
        if (!proven || line.ValueKind != JsonValueKind.Object || !line.TryGetProperty("event", out JsonElement kind) || kind.ValueKind != JsonValueKind.String || kind.ValueEquals(StartRefused) || OwnOfTheLog.Any(kind.ValueEquals))
        {
            return;
        }

        if (kind.ValueEquals(Started) || Ends.Any(kind.ValueEquals))
        {
            running = kind.ValueEquals(Started);
            IsKnown = true;
        }

        if (line.TryGetProperty("time", out JsonElement time) && time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out DateTimeOffset at))
        {
            LastSign = at;
        }
    }
}
