using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmFacts
{
    internal static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan SpaceGrace = TimeSpan.FromMinutes(1);
    private const int ReplyWindow = 60;
    private static readonly Dictionary<string, EventKind> Kinds = Events.All.ToDictionary(LogLine.EventCode, StringComparer.Ordinal);
    private readonly Dictionary<int, Hit> hits = [];
    private readonly HashSet<int> found = [];
    private readonly long[] failedAt = new long[ReplyWindow];
    private readonly long[] failedCount = new long[ReplyWindow];
    private Run? previous;
    private Run? current;
    private DateTimeOffset? spaceAt;
    private bool holding;

    public DateTimeOffset? Answer { get; private set; }
    public DateTimeOffset? Reply { get; private set; }
    public long AnswerLines { get; private set; }
    public bool? Ahead { get; private set; }
    public string AheadMark { get; private set; } = "";
    public DateTimeOffset? Healthy { get; private set; }
    public long FailedReplies { get; private set; }
    public DateTimeOffset? Stopped { get; private set; }
    public DateTimeOffset? Crashed { get; private set; }
    public DateTimeOffset? Started { get; private set; }
    public DateTimeOffset? SpaceStart { get; private set; }
    public AlarmSurge[] Surges { get; } = [new(), new(), new(), new(), new(), new(), new()];
    public IEnumerable<KeyValuePair<int, Hit>> Hits => hits.Where(static one => IsEvent(one.Key));
    public List<(int Key, Hit? Hit, DateTimeOffset At, string Mark)> Ends { get; } = [];
    public List<(int Key, AlarmSurge.Episode Episode)> Past { get; } = [];
    public List<long> Lost { get; } = [];
    public Run? Current => current;
    public double Baseline => previous?.Rate ?? 0;
    public bool SawLog { get; private set; }

    public Hit? TakeHit(int key) => hits.Remove(key, out Hit? hit) ? hit : null;

    public void StartAnew(DateTimeOffset now)
    {
        for (int kind = 0; kind < Surges.Length; kind++)
        {
            Surges[kind] = new();
        }

        Array.Clear(failedAt);
        Array.Clear(failedCount);
        Answer = NotAfter(Answer, now);
        Reply = NotAfter(Reply, now);
        Healthy = NotAfter(Healthy, now);
        Stopped = NotAfter(Stopped, now);
        Crashed = NotAfter(Crashed, now);
        Started = NotAfter(Started, now);
        SpaceStart = NotAfter(SpaceStart, now);
        spaceAt = NotAfter(spaceAt, now);
    }

    public void Begin()
    {
        foreach (int key in hits.Keys.Where(IsEvent).ToArray())
        {
            hits.Remove(key);
        }

        Ahead = null;
        Ends.Clear();
        Past.Clear();
        Lost.Clear();
    }

    public bool Take(JsonElement line, bool fresh, DateTimeOffset now, DateTimeOffset? away, IReadOnlyDictionary<int, Alarm> saved)
    {
        if (!AlarmBook.TimeOf(line, out DateTimeOffset at))
        {
            return false;
        }

        string chain = Text(line, "chain");
        string mark = chain.Length == 64 ? chain[..32] + "." + chain[32..] : "";
        bool ahead = ComputerClock.IsAhead(at, now);
        SawLog = true;
        if (ahead)
        {
            at = now;
            Ahead = true;
            AheadMark = mark;
        }
        else
        {
            Ahead ??= fresh ? false : null;
            if (holding)
            {
                ForEachSurge((surge, past) => surge.Release(at, away, past));
                holding = false;
            }
        }

        EventKind? kind = Kinds.GetValueOrDefault(Text(line, "event"));
        int code = kind?.Number ?? 0;
        long times = Math.Clamp(Number(line, "times", 1), 1, Alarm.MaxCount);
        long status = Number(line, "status", 0);
        int[] ends = code switch
        {
            100 => [101, 901, 1101],
            621 => [620],
            903 => [901],
            905 => [907],
            1106 => [1101],
            907 when at - SpaceStart >= SpaceGrace => [907],
            _ => [],
        };
        foreach (int end in ends)
        {
            Alarm? old = saved.GetValueOrDefault(end);
            DateTimeOffset? seen = hits.TryGetValue(end, out Hit? hit) ? hit.Last : old?.Last;
            if (end == 1101 && code == 100 && at - seen < SpaceGrace)
            {
                continue;
            }

            if (old?.Mark == mark)
            {
                found.Add(end);
                hits.Remove(end);
            }
            else if (hits.Remove(end) || old is { Open: true } && (fresh || found.Contains(end) || at > old.Last))
            {
                Ends.Add((end, hit, at, mark));
            }
        }

        switch (code)
        {
            case 100:
                Started = at;
                Stopped = null;
                Crashed = null;
                SpaceStart = at - spaceAt < SpaceGrace ? null : at;
                Start(Text(line, "version"));
                break;
            case 102 or 104:
                Stopped ??= at;
                break;
            case 105:
                Crashed = at;
                Stopped = null;
                break;
            case 200:
                Answer = Later(Answer, at);
                Reply = fresh || !ahead ? Later(Reply, at) : Reply;
                AnswerLines++;
                break;
            case 620:
                Healthy = null;
                break;
            case 621:
                Healthy = at;
                break;
            case 903 when line.TryGetProperty("times", out _) && Number(line, "times", 0) > 0:
                if (fresh || at > (away ?? now.AddDays(-1)))
                {
                    Lost.Add(times);
                }
                break;
            case 907:
                SpaceStart = null;
                spaceAt = at;
                break;
        }

        if (code != 200 && status is >= 500 and <= 599)
        {
            Reply = fresh || !ahead ? Later(Reply, at) : Reply;
            FailedReplies += times;
            long second = at.ToUnixTimeSeconds();
            if (second > 0)
            {
                int slot = (int)(second % ReplyWindow);
                if (failedAt[slot] <= second)
                {
                    failedCount[slot] = failedAt[slot] == second ? Alarm.Add(failedCount[slot], times) : times;
                    failedAt[slot] = second;
                }
            }
        }

        bool failed = code == 801 || code == 900 && status >= 500;
        if (failed || code == 200 && status is >= 100 and <= 599)
        {
            Start(Text(line, "version"));
            current?.Add(times, failed);
        }

        int refusal = code switch { 400 => 0, 402 or 310 => 1, 300 or 500 => 2, 600 => 3, 401 => 4, 700 => 5, 801 => 6, _ => -1 };
        if (refusal >= 0 && at.ToUnixTimeSeconds() > 0)
        {
            int key = Alarm.SurgeKeys[refusal];
            if (!ahead)
            {
                Surges[refusal].Add(at, times, away, episode => Past.Add((key, episode)));
            }
            else if (saved.GetValueOrDefault(key) is { Open: false } over && over.Mark == mark)
            {
                Surges[refusal].Drop();
            }
            else
            {
                Surges[refusal].Hold(times);
                holding = true;
            }

            if (fresh || at > now.AddSeconds(-AlarmSurge.Window))
            {
                Record(key, at, times, mark, fresh, saved);
            }
        }

        if (code != 903 && (kind is not null && Alarm.IsSiteAlarm(kind)
            || Text(line, "weight") == "Alarm" && code is not (>= 1010 and <= 1019)))
        {
            int key = code == 0 ? UnknownKey(Text(line, "event")) : code;
            if (fresh || at >= (away ?? now.AddDays(-1)) || saved.ContainsKey(key))
            {
                Record(key, at, times, mark, fresh, saved);
            }
        }

        return true;
    }

    public long RecentFailures(DateTimeOffset now)
    {
        long first = now.ToUnixTimeSeconds() - ReplyWindow + 1;
        long count = 0;
        for (int slot = 0; slot < ReplyWindow; slot++)
        {
            if (failedAt[slot] >= first && failedAt[slot] <= now.ToUnixTimeSeconds())
            {
                count += failedCount[slot];
            }
        }

        return count;
    }

    public void Finish(DateTimeOffset now, DateTimeOffset? away) => ForEachSurge((surge, past) => surge.Finish(now, away, past));

    private void ForEachSurge(Action<AlarmSurge, Action<AlarmSurge.Episode>> act)
    {
        for (int kind = 0; kind < Surges.Length; kind++)
        {
            int key = Alarm.SurgeKeys[kind];
            act(Surges[kind], episode => Past.Add((key, episode)));
        }
    }

    private static bool IsEvent(int key) => key > 0 || key == Alarm.Unknown;

    private static DateTimeOffset? NotAfter(DateTimeOffset? at, DateTimeOffset now) => at > now ? now : at;

    public long MoreFailures() => current is { Requests: >= 50, Failures: >= 10 } after && previous is not null
        && Worse(after.Rate, previous.Rate) ? after.Failures : 0;

    public static bool Worse(double rate, double baseline) => rate >= 3 * baseline && rate - baseline >= 0.05;

    private static int UnknownKey(string code) =>
        code.Length == 8 && code.StartsWith("WEB-", StringComparison.Ordinal) && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(code.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture, out int number) && Alarm.IsEventKey(number)
            ? number : Alarm.Unknown;

    private void Record(int key, DateTimeOffset at, long times, string mark, bool fresh, IReadOnlyDictionary<int, Alarm> saved)
    {
        if (saved.TryGetValue(key, out Alarm? alarm))
        {
            if (mark == alarm.Mark)
            {
                found.Add(key);
                hits.Remove(key);
                Ends.RemoveAll(one => one.Key == key);
                return;
            }

            if (!fresh && at <= alarm.Last && !found.Contains(key))
            {
                return;
            }
        }

        Hit hit = hits.GetValueOrDefault(key) ?? new(at, at, 0, "");
        hits[key] = new(at < hit.First ? at : hit.First, Later(hit.Last, at), Alarm.Add(hit.Count, times), mark);
    }

    private void Start(string version)
    {
        if (current?.Version == version)
        {
            return;
        }

        if (current is { Requests: >= 50 })
        {
            previous = current;
        }

        current = new(version);
    }

    private static DateTimeOffset Later(DateTimeOffset? old, DateTimeOffset at) => old > at ? old.Value : at;

    internal static string Text(JsonElement line, string name) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long Number(JsonElement line, string name, long other) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long count) ? count : other;

    internal sealed record Hit(DateTimeOffset First, DateTimeOffset Last, long Count, string Mark);

    internal sealed class Run(string version)
    {
        private const int Window = 200;
        private readonly bool[] recent = new bool[Window];
        private int next;
        private int failedRecently;

        public string Version { get; } = version;
        public string Id { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        public long Requests { get; private set; }
        public long Failures { get; private set; }
        public double Rate => (double)Failures / Requests;
        public double RecentRate => (double)failedRecently / Window;

        public void Add(long count, bool failed)
        {
            Requests += count;
            Failures += failed ? count : 0;
            if (count >= Window)
            {
                Array.Fill(recent, failed);
                failedRecently = failed ? Window : 0;
                next = 0;
                return;
            }

            for (int at = 0; at < count; at++)
            {
                failedRecently += (failed ? 1 : 0) - (recent[next] ? 1 : 0);
                recent[next] = failed;
                next = (next + 1) % Window;
            }
        }
    }
}
