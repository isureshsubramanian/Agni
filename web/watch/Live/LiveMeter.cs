using System.Collections.Concurrent;

namespace AgniWatch.Live;

public sealed class LiveMeter
{
    public const string Other = "(unknown address)";
    private const int MostSteps = 50;
    private const int MostTraces = 50;
    private const int MostShown = 20;

    private readonly Dictionary<string, LiveSeries> addresses;
    private readonly ConcurrentDictionary<string, StepSum> steps = new(StringComparer.Ordinal);
    private readonly LiveSeries all = new();
    private readonly List<(string Name, string Unit, Func<long> Now, Func<long> Most)> gauges = [];
    private readonly Lock gate = new();
    private readonly Queue<LiveTrace> slow = new();
    private readonly Queue<LiveTrace> failed = new();
    private readonly LiveTarget target;
    private readonly TimeProvider time;
    private readonly string version;
    private readonly DateTimeOffset started;
    private readonly long begin;
    private long lastSuccessfulCheck;

    public LiveMeter(IEnumerable<string> names, LiveTarget target, string version, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(time);
        addresses = names.Append(Other).Distinct(StringComparer.Ordinal).ToDictionary(static name => name, static _ => new LiveSeries(), StringComparer.Ordinal);
        this.target = target;
        this.time = time;
        this.version = version;
        started = time.GetUtcNow();
        begin = time.GetTimestamp();
    }

    public LiveTarget Target => target;

    public Func<string> Switch { get; set; } = static () => "";

    public Func<bool?> SwitchesRead { get; set; } = static () => null;

    public Func<bool?> LogRoom { get; set; } = static () => null;

    internal long TraceChanges { get; private set; }

    public void AddGauge(string name, string unit, Func<long> now, Func<long> most) => gauges.Add((name, unit, now, most));

    public void Count(string address, LiveResult result, TimeSpan own) =>
        Count(address, result, own, replyDue: result == LiveResult.Answered);

    internal void Count(string address, LiveResult result, TimeSpan own, bool replyDue)
    {
        bool judged = result == LiveResult.Answered;
        double milliseconds = judged ? own.TotalMilliseconds : 0;
        LiveCount one = new(1, result == LiveResult.Refused ? 1 : 0, result == LiveResult.Failed ? 1 : 0, judged ? 1 : 0,
            judged && milliseconds > target.Milliseconds ? 1 : 0, milliseconds, milliseconds) { Replies = replyDue ? 1 : 0 };
        long now = Slot;
        all.Add(one, now);
        (addresses.GetValueOrDefault(address) ?? addresses[Other]).Add(one, now);
    }

    public void Step(string name, TimeSpan taken, bool refused)
    {
        if (!steps.TryGetValue(name, out StepSum? sum))
        {
            sum = steps.Count < MostSteps ? steps.GetOrAdd(name, _ => new StepSum(steps.Count)) : steps.GetOrAdd(Other, static _ => new StepSum(MostSteps));
        }

        sum.Add(taken.TotalMilliseconds, refused);
        if (!refused && name == LiveStep.OwnVisit)
        {
            Interlocked.Exchange(ref lastSuccessfulCheck, time.GetUtcNow().UtcTicks);
        }
    }

    public void Keep(LiveTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        lock (gate)
        {
            Queue<LiveTrace> kept = trace.Status >= 500 ? failed : slow;
            kept.Enqueue(trace);
            if (kept.Count > MostTraces)
            {
                kept.Dequeue();
            }

            TraceChanges++;
        }
    }

    public LiveTrace[] Traces()
    {
        lock (gate)
        {
            return [.. slow.Concat(failed).OrderBy(static trace => trace.Time)];
        }
    }

    public LiveCount FiveMinutes() => all.FiveMinutes(Slot);

    public LiveState Now(bool healthy, bool stopped)
    {
        long now = Slot;
        long check = Interlocked.Read(ref lastSuccessfulCheck);
        return new LiveState(time.GetUtcNow(), started, version, stopped, healthy, target, all.Minute(now), all.FiveMinutes(now), all.All,
            [.. addresses.Select(one => new LiveAddress(one.Key, one.Value.Minute(now), one.Value.All)).Where(static one => one.All.Requests > 0)
                .OrderByDescending(static one => one.Minute.Requests).ThenByDescending(static one => one.All.Requests).Take(MostShown)],
            [.. steps.ToArray().OrderBy(static one => one.Value.Place).Select(static one => one.Value.Tell(one.Key))],
            [.. gauges.Select(static one => new LiveGauge(one.Name, one.Now(), one.Most(), one.Unit))],
            Dotnet.DotnetCheck.VersionInside, Switch(), SwitchesRead(), LogRoom())
        { LastSuccessfulCheck = check == 0 ? null : new DateTimeOffset(check, TimeSpan.Zero) };
    }

    private long Slot => LiveSeries.SlotOf(time.GetElapsedTime(begin));

    private sealed class StepSum(int place)
    {
        public int Place => place;

        private readonly Lock gate = new();
        private long times;
        private long refusals;
        private double milliseconds;
        private double slowest;

        public void Add(double taken, bool refused)
        {
            lock (gate)
            {
                times++;
                refusals += refused ? 1 : 0;
                milliseconds += taken;
                slowest = Math.Max(slowest, taken);
            }
        }

        public LiveStep Tell(string name)
        {
            lock (gate)
            {
                return new LiveStep(name, times, refusals, milliseconds, slowest);
            }
        }
    }
}
