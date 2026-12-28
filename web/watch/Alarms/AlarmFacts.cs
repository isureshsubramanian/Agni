using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmFacts
{
    internal static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(15);
    private const int Window = 300;
    private const int Hour = 3600;
    private static readonly Dictionary<string, EventKind> Kinds = Events.All.ToDictionary(LogLine.EventCode, StringComparer.Ordinal);
    private readonly Dictionary<int, Hit> hits = [];
    private readonly HashSet<int> found = [];
    private readonly long[,] counts = new long[3, Hour + Window];
    private readonly long[,] seconds = new long[3, Hour + Window];
    private Run? previous;
    private Run? current;

    public DateTimeOffset? Answer { get; private set; }
    public DateTimeOffset? Healthy { get; private set; }
    public bool SawLog { get; private set; }
    public bool Stopped { get; private set; }

    public void Begin()
    {
        hits.Clear();
        found.Clear();
    }

    public IReadOnlyDictionary<int, Hit> Hits => hits;

    public bool Take(JsonElement line, bool fresh, DateTimeOffset now, IReadOnlyDictionary<int, Alarm> saved)
    {
        if (!line.TryGetProperty("time", out JsonElement stamp) || stamp.ValueKind != JsonValueKind.String
            || !stamp.TryGetDateTimeOffset(out DateTimeOffset at))
        {
            return false;
        }

        if (at > now + QuietTime)
        {
            return false;
        }

        SawLog = true;
        EventKind? kind = Kinds.GetValueOrDefault(Text(line, "event"));
        int code = kind?.Number ?? 0;
        long times = Math.Clamp(Number(line, "times", 1), 1, 1_000_000_000_000);
        long status = Number(line, "status", 0);
        switch (code)
        {
            case 100:
                Stopped = false;
                Start(Text(line, "version"));
                break;
            case 102 or 105:
                Stopped = true;
                break;
            case 200:
                Answer = Later(Answer, at);
                break;
            case 620:
                Healthy = null;
                break;
            case 621:
                Healthy = Later(Healthy, at);
                break;
        }

        if (status is >= 100 and <= 599)
        {
            Run run = current ??= new(Text(line, "version"));
            run.Requests += times;
            if (status >= 500)
            {
                run.Failures += times;
            }
        }

        int refusal = code switch { 400 => 0, 402 or 310 => 1, 300 or 500 => 2, _ => -1 };
        long second = at.ToUnixTimeSeconds();
        if (refusal >= 0 && second > 0 && second <= now.ToUnixTimeSeconds() && second > now.ToUnixTimeSeconds() - Hour - Window)
        {
            AddRefusals(refusal, second, times);
            if (second > now.ToUnixTimeSeconds() - Window)
            {
                Record(Alarm.Keys - refusal, at, times, Text(line, "chain"), fresh, saved);
            }
        }

        if (kind is not null && Alarm.IsSiteAlarm(kind) || Text(line, "weight") == "Alarm" && code is not (>= 1010 and <= 1019))
        {
            Record(code == 0 ? UnknownKey(Text(line, "event")) : code, at, times, Text(line, "chain"), fresh, saved);
        }

        return true;
    }

    public long Refusals(int kind, DateTimeOffset now)
    {
        long latest = now.ToUnixTimeSeconds(), recent = 0, before = 0;
        for (int age = 0; age < Hour + Window; age++)
        {
            long second = latest - age;
            if (second <= 0)
            {
                break;
            }

            int slot = (int)(second % (Hour + Window));
            if (seconds[kind, slot] == second)
            {
                if (age < Window)
                {
                    recent += counts[kind, slot];
                }
                else
                {
                    before += counts[kind, slot];
                }
            }
        }

        return recent >= 20 && recent >= 4.0 * before / 12 + 10 ? recent : 0;
    }

    public long MoreFailures()
    {
        if (current is not { Requests: >= 50, Failures: >= 10 } after || previous is not { Requests: >= 50 } before)
        {
            return 0;
        }

        double was = (double)before.Failures / before.Requests;
        double rate = (double)after.Failures / after.Requests;
        return rate >= 3 * was && rate - was >= 0.05 ? after.Failures : 0;
    }

    private static int UnknownKey(string code) =>
        code.Length == 8 && code.StartsWith("WEB-", StringComparison.Ordinal) && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(code.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture, out int number) && Alarm.IsEventKey(number)
            ? number : Alarm.Unknown;

    private void Record(int key, DateTimeOffset at, long times, string chain, bool fresh, IReadOnlyDictionary<int, Alarm> saved)
    {
        if (chain.Length != 64)
        {
            return;
        }

        string mark = chain[..32] + "." + chain[32..];
        if (saved.TryGetValue(key, out Alarm? alarm))
        {
            if (mark == alarm.Mark)
            {
                found.Add(key);
                return;
            }

            if (!fresh && at <= alarm.Last && !found.Contains(key))
            {
                return;
            }
        }

        Hit hit = hits.GetValueOrDefault(key) ?? new(at, at, 0, "");
        hits[key] = new(at < hit.First ? at : hit.First, Later(hit.Last, at), hit.Count + times, mark);
    }

    private void AddRefusals(int kind, long second, long times)
    {
        int slot = (int)(second % (Hour + Window));
        if (seconds[kind, slot] != second)
        {
            seconds[kind, slot] = second;
            counts[kind, slot] = 0;
        }

        counts[kind, slot] += times;
    }

    private void Start(string version)
    {
        if (current?.Version != version)
        {
            previous = current;
            current = new(version);
        }
    }

    private static DateTimeOffset Later(DateTimeOffset? old, DateTimeOffset at) => old > at ? old.Value : at;

    internal static string Text(JsonElement line, string name) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long Number(JsonElement line, string name, long other) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long count) ? count : other;

    internal sealed record Hit(DateTimeOffset First, DateTimeOffset Last, long Count, string Mark);

    private sealed class Run(string version)
    {
        public string Version { get; } = version;
        public long Requests { get; set; }
        public long Failures { get; set; }
    }
}
