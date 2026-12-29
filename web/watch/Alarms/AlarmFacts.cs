using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

internal sealed class AlarmFacts
{
    internal static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReplyWindow = TimeSpan.FromMinutes(1) + Repeats.Window;
    private static readonly Dictionary<string, EventKind> Kinds = Events.All.ToDictionary(LogLine.EventCode, StringComparer.Ordinal);
    private readonly Dictionary<int, Hit> surgeHits = [];
    private readonly HashSet<int> found = [];
    private readonly (long Second, long Replies, long Failures)[] recorded = new (long, long, long)[120];
    private DateTimeOffset? lostAt;
    private Run? previous;
    private Run? current;
    private bool holding;

    public AlarmFacts() => Surges = NewSurges();

    public bool? Ahead { get; private set; }
    public string AheadMark { get; private set; } = "";
    public DateTimeOffset? RecordedReply { get; private set; }
    public DateTimeOffset? ConfirmedVisit { get; private set; }
    public DateTimeOffset? Stopped { get; private set; }
    public DateTimeOffset? Crashed { get; private set; }
    public DateTimeOffset? Started { get; private set; }
    public DateTimeOffset? Served { get; private set; }
    public Dictionary<int, AlarmSurge> Surges { get; private set; }
    public Dictionary<int, Hit> Hits { get; } = [];
    public List<(int Key, Hit? Hit, DateTimeOffset At, string Mark, long Lost)> Ends { get; } = [];
    public List<(int Key, AlarmSurge.Episode Episode)> Past { get; } = [];
    public List<long> Lost { get; } = [];
    public Run? Current => current;
    public double Baseline => previous?.Rate ?? 0;
    public bool SawLog { get; private set; }
    public bool Interrupted { get; private set; }
    public DateTimeOffset? LatestEntry { get; private set; }

    public Hit? TakeHit(int key) => surgeHits.Remove(key, out Hit? hit) ? hit : null;

    private Dictionary<int, AlarmSurge> NewSurges() =>
        Alarm.SurgeKeys.ToDictionary(static key => key, key => new AlarmSurge(episode => Past.Add((key, episode))));

    public void StartAnew(DateTimeOffset now)
    {
        Surges = NewSurges();
        Array.Clear(recorded);
        lostAt = NotAfter(lostAt, now);
        ConfirmedVisit = RecordedReply = null;
        Stopped = NotAfter(Stopped, now);
        Crashed = NotAfter(Crashed, now);
        Started = NotAfter(Started, now);
    }

    public void Begin()
    {
        Hits.Clear();
        LatestEntry = null;
        Interrupted = false;
        Ahead = null;
        Served = null;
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

        string? mark = null;
        string Mark() => mark ??= Marker(line);
        DateTimeOffset recordedAt = at;
        bool ahead = ComputerClock.IsAhead(at, now);
        SawLog = true;
        if (ahead)
        {
            at = now;
            Ahead = true;
            AheadMark = Mark();
        }
        else
        {
            Ahead ??= fresh ? false : null;
            if (holding)
            {
                foreach (AlarmSurge surge in Surges.Values)
                {
                    surge.Release(at, away);
                }
                holding = false;
            }
        }

        string name = Text(line, "event");
        EventKind? kind = Kinds.GetValueOrDefault(name);
        int code = kind?.Number ?? 0;
        LatestEntry = at;
        bool resumed = code == Events.LogResumed.Number;
        bool certificate = kind == Events.CertificateUsable || kind == Events.CertificateRenewed;
        bool recovery = resumed || code == Events.HealthyAgain.Number || certificate;
        long reported = Number(line, "times", 0);
        bool validTime = !ahead && at <= now;
        if (code == Events.HealthyAgain.Number && (!validTime || Text(line, "detail") != Events.ConfirmedOwnVisit))
        {
            return true;
        }
        Interrupted |= code is 901 or 902 or 908 || code == 903 && reported > 0;
        long times = Math.Clamp(reported, 1, Alarm.MaxCount);
        long status = Number(line, "status", 0);
        foreach (int end in AlarmRules.EndedBy(code))
        {
            Alarm? old = saved.GetValueOrDefault(end);
            DateTimeOffset evidence = certificate ? recordedAt : at;
            if (resumed && (!validTime || at < Started || line.TryGetProperty("times", out _) && Number(line, "times", -1) < 0)
                || certificate && evidence < Started
                || recovery && (evidence <= Hits.GetValueOrDefault(end)?.Last || evidence <= old?.Last))
            {
                continue;
            }

            bool pending = Hits.Remove(end, out Hit? hit);
            if (old?.Mark == Mark())
            {
                found.Add(end);
                if (certificate)
                {
                    Ends.RemoveAll(one => one.Key == end);
                }
            }
            else if (pending || old is { Open: true } && (fresh || found.Contains(end) || recovery))
            {
                Ends.Add((end, hit, evidence, Mark(), resumed ? reported : 0));
            }
        }

        switch (code)
        {
            case 100:
                Served = RecordedReply = null;
                Array.Clear(recorded);
                lostAt = null;
                Started = at;
                Stopped = null;
                Crashed = null;
                Start(line);
                break;
            case 102 when validTime:
                Served = null;
                Stopped = at;
                Crashed = null;
                break;
            case 105 when validTime:
                Served = null;
                Crashed = at;
                Stopped = null;
                break;
            case 200 when validTime && status is >= 100 and <= 599:
                RecordedReply = at;
                if (fresh && status >= 200 && !(Started > at) && !(Stopped >= at) && !(Crashed >= at))
                {
                    Served = Later(Served, at);
                }
                break;
            case 901:
                RecordedReply = null;
                break;
            case 620:
                ConfirmedVisit = null;
                break;
            case 621:
                ConfirmedVisit = at;
                break;
            case 903 when reported > 0:
                lostAt = at;
                if (fresh || at > (away ?? now.AddDays(-1)))
                {
                    Lost.Add(times);
                }
                break;
        }

        if (code == 200 || status is >= 500 and <= 599)
        {
            long second = at.ToUnixTimeSeconds();
            if (second > 0)
            {
                ref var slot = ref recorded[second % recorded.Length];
                if (slot.Second < second)
                {
                    slot = (second, 0, 0);
                }

                if (slot.Second == second)
                {
                    ref long count = ref (code == 200 ? ref slot.Replies : ref slot.Failures);
                    count = Alarm.Add(count, times);
                }
            }
        }

        ReleaseOutcome outcome = Events.ForRelease(code, status);
        if (outcome != ReleaseOutcome.Excluded)
        {
            Start(line);
            Alarm? warning = saved.GetValueOrDefault(Alarm.Version);
            current?.Add(times, outcome == ReleaseOutcome.Failed, warning is { Open: true } ? warning.Since : null,
                validTime ? at : null);
        }

        int category = code switch
        {
            400 => Alarm.Keys, 402 or 310 => Alarm.Addresses, 300 or 500 => Alarm.Unclear,
            600 => Alarm.Limits, 401 => Alarm.Denied, 700 => Alarm.Foreign, 801 => Alarm.Copies,
            _ => 0,
        };
        if (category != 0 && at.ToUnixTimeSeconds() > 0)
        {
            AlarmSurge surge = Surges[category];
            long secondary = code is 310 or 500 ? times : 0;
            if (!ahead)
            {
                surge.Add(at, times, secondary, away);
            }
            else if (saved.GetValueOrDefault(category) is { Open: false } over && over.Mark == Mark())
            {
                surge.Drop();
            }
            else
            {
                surge.Hold(times, secondary);
                holding = true;
            }

            if (fresh || at > now.AddSeconds(-AlarmSurge.Window))
            {
                Record(surgeHits, category, at, times, Mark(), fresh, saved);
            }
        }

        if (code != 903 && (kind is not null && Alarm.IsSiteAlarm(kind)
            || code is not (>= 1010 and <= 1019) && line.TryGetProperty("weight", out JsonElement weight)
                && weight.ValueKind == JsonValueKind.String && weight.ValueEquals("Alarm"u8)))
        {
            int key = code == 0 ? UnknownKey(name) : code;
            if (fresh || at >= (away ?? now.AddDays(-1)) || saved.ContainsKey(key))
            {
                Record(Hits, key, Alarm.Certificate(key) ? recordedAt : at, times, Mark(), fresh, saved);
            }
        }

        return true;
    }

    public ReplyCheck CompareReplies(LiveState state)
    {
        long last = state.Time.ToUnixTimeSeconds();
        long first = Math.Max(state.Started.ToUnixTimeSeconds(), last - (long)ReplyWindow.TotalSeconds);
        if (lostAt?.ToUnixTimeSeconds() >= first)
        {
            return ReplyCheck.Unknown;
        }

        long replies = 0, failures = 0;
        foreach (var entry in recorded)
        {
            if (entry.Second >= first && entry.Second <= last)
            {
                replies += entry.Replies;
                failures += entry.Failures;
            }
        }

        LiveCount minute = state.Minute;
        if ((minute.Replies ?? minute.Judged) > replies || minute.Failed > failures)
        {
            return ReplyCheck.Missing;
        }

        return minute.Replies is null && minute.Judged != minute.Requests - minute.Refused - minute.Failed
            ? ReplyCheck.Unknown : ReplyCheck.Matched;
    }

    public void Finish(DateTimeOffset now, DateTimeOffset? away)
    {
        foreach (AlarmSurge surge in Surges.Values)
        {
            surge.Finish(now, away);
        }
    }

    private static string Marker(JsonElement line)
    {
        string chain = Text(line, "chain");
        return chain.Length == 64 ? string.Concat(chain.AsSpan(0, 32), ".", chain.AsSpan(32)) : "";
    }

    private static DateTimeOffset? NotAfter(DateTimeOffset? at, DateTimeOffset now) => at > now ? now : at;

    public long MoreFailures() => current is { Requests: >= 50, Failures: >= 10 } after && previous is not null
        && Worse(after.Failures, after.Requests, previous.Rate) ? after.Failures : 0;

    private static bool Worse(long failures, long requests, double baseline)
    {
        double tripleLimit = failures / (3d * requests);
        double fivePointLimit = (20d * failures - requests) / (20d * requests);
        return baseline <= tripleLimit && baseline <= fivePointLimit;
    }

    private static int UnknownKey(string code) =>
        code.Length == 8 && code.StartsWith("WEB-", StringComparison.Ordinal) && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(code.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture, out int number) && Alarm.IsEventKey(number)
            ? number : Alarm.Unknown;

    private void Record(Dictionary<int, Hit> hits, int key, DateTimeOffset at, long times, string mark, bool fresh, IReadOnlyDictionary<int, Alarm> saved)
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

        hits[key] = hits.TryGetValue(key, out Hit? hit)
            ? new(at < hit.First ? at : hit.First, Later(hit.Last, at), Alarm.Add(hit.Count, times), mark)
            : new(at, at, times, mark);
    }

    private void Start(JsonElement line)
    {
        bool hasVersion = line.TryGetProperty("version", out JsonElement field) && field.ValueKind == JsonValueKind.String;
        if (current is not null && (hasVersion ? field.ValueEquals(current.Version) : current.Version.Length == 0))
        {
            return;
        }

        if (current is { Requests: >= 50 })
        {
            previous = current;
        }

        current = new(hasVersion ? field.GetString() ?? "" : "");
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
        private DateTimeOffset? warningSince;
        private long laterFailures;
        private readonly bool[] recent = new bool[Window];
        private int next;

        public string Version { get; } = version;
        public string Id { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        public long Requests { get; private set; }
        public long Failures { get; private set; }
        public double Rate => (double)Failures / Requests;
        private long LaterRequests { get; set; }

        public bool RecentWorse(double baseline) => Worse(recent.AsSpan().Count(true), Window, baseline);

        public bool Improved(bool same, double baseline) => same
            ? LaterRequests >= Window && !RecentWorse(baseline)
            : LaterRequests >= 50 && !Worse(laterFailures, LaterRequests, baseline);

        public void Add(long count, bool failed, DateTimeOffset? since, DateTimeOffset? at)
        {
            Requests += count;
            Failures += failed ? count : 0;
            if (since != warningSince)
            {
                warningSince = since;
                LaterRequests = laterFailures = 0;
            }

            if (since.HasValue)
            {
                if (!(at > since))
                {
                    return;
                }

                LaterRequests += count;
                laterFailures += failed ? count : 0;
            }

            int length = (int)Math.Min(count, Window);
            int first = Math.Min(Window - next, length);
            recent.AsSpan(next, first).Fill(failed);
            recent.AsSpan(0, length - first).Fill(failed);
            next = (next + length) % Window;
        }
    }
}
