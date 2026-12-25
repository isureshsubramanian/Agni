namespace Agni.Web;

internal sealed class RefusedLog(IRequestLog log, TimeProvider clock)
{
    public const int WrittenEachMinute = 10;

    private readonly Dictionary<string, int> _refused = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private long _minute;

    public bool ShouldWrite(bool refused, string what)
    {
        DateTimeOffset now = clock.GetUtcNow();
        long minute = now.ToUnixTimeSeconds() / 60;
        var summaries = new List<RefusedSummaryLine>();
        bool write = true;
        lock (_gate)
        {
            if (minute != _minute)
            {
                summaries.AddRange(_refused.Where(static pair => pair.Value > WrittenEachMinute).Select(pair => new RefusedSummaryLine(now, pair.Key, pair.Value)));
                _refused.Clear();
                _minute = minute;
            }

            if (refused)
            {
                int count = _refused.GetValueOrDefault(what) + 1;
                _refused[what] = count;
                write = count <= WrittenEachMinute;
            }
        }

        foreach (RefusedSummaryLine summary in summaries)
        {
            log.Write(summary);
        }

        return write;
    }
}
