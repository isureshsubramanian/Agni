using AgniWatch.Live;

namespace AgniWatch.Alarms;

public sealed class AlarmWatch : IAsyncDisposable
{
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AskAgain = TimeSpan.FromHours(1);
    private static readonly TimeSpan Past = TimeSpan.FromMinutes(5);
    private readonly string folder;
    private readonly string version;
    private readonly IAlarmWay screen;
    private readonly TimeProvider time;
    private readonly long started;
    private readonly AlarmTail tail;
    private readonly LiveFolder live;
    private readonly AlarmFacts facts = new();
    private readonly AlarmBook book = new();
    private readonly Dictionary<int, (Alarm Alarm, EventKind Kind)> dirty = [];
    private readonly List<string> notices = [];
    private FileEventLog? file;
    private LiveState? lastLive;
    private DateTimeOffset? waitingForLog;
    private DateTimeOffset? lastAnswer;
    private int changes;
    private bool loaded;
    private bool fileBad;
    private DateOnly copied;
    private readonly Func<CancellationToken, Task<bool?>>? dotnet;
    private Task<bool?>? asking;
    private long? askedAt;

    public AlarmWatch(string folder, string version, IAlarmWay screen, TimeProvider time, Func<CancellationToken, Task<bool?>>? dotnet = null)
    {
        this.dotnet = dotnet;
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(time);
        this.folder = Path.GetFullPath(folder);
        this.version = version;
        this.screen = screen;
        this.time = time;
        tail = new(this.folder, time);
        live = new(this.folder);
        started = time.GetTimestamp();
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(Often, time);
        do
        {
            await PollAsync(cancellationToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask DisposeAsync()
    {
        if (file is not null)
        {
            await file.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task PollAsync(CancellationToken cancellationToken)
    {
        bool root = await Task.Run(() => Sample(cancellationToken), cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = time.GetUtcNow();
        AskDotnet(now, cancellationToken);
        bool written = root && !fileBad && await Task.Run(Save, cancellationToken).ConfigureAwait(false);
        Condition(Alarm.File, written || !Directory.Exists(folder) && dirty.Count == 0 ? 0 : 1, now);
        bool shown = true;
        foreach (string message in notices)
        {
            shown &= await screen.TellAsync(message, cancellationToken).ConfigureAwait(false);
        }

        if (notices.Count != 0)
        {
            Condition(Alarm.Screen, shown ? 0 : 1, now, tell: false);
        }
        else if (book.Latest.GetValueOrDefault(Alarm.Screen) is { Open: true } screenAlarm)
        {
            Alarm ended = screenAlarm with { Ended = now };
            if (await screen.TellAsync(ended.Text(time.LocalTimeZone), cancellationToken).ConfigureAwait(false))
            {
                Change(ended, Events.AlarmEnded, tell: false);
            }
        }

        notices.Clear();
        if (written && dirty.Count > 0 && !await Task.Run(Save, cancellationToken).ConfigureAwait(false))
        {
            Condition(Alarm.File, 1, now);
            foreach (string message in notices)
            {
                await screen.TellAsync(message, cancellationToken).ConfigureAwait(false);
            }

            notices.Clear();
        }
    }

    private void AskDotnet(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (asking is { IsCompleted: true } answered)
        {
            asking = null;
            if (answered.IsCompletedSuccessfully && answered.Result is { } needed)
            {
                Condition(Alarm.Dotnet, needed ? 1 : 0, now);
            }

            _ = answered.Exception;
        }

        if (dotnet is not null && asking is null && (askedAt is not { } last || time.GetElapsedTime(last) >= AskAgain))
        {
            askedAt = time.GetTimestamp();
            asking = dotnet(cancellationToken);
        }
    }

    private bool Sample(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool root = IsPrivate(folder);
        if (!loaded && root)
        {
            fileBad = book.Read(folder, time, cancellationToken) is TailResult.Broken or TailResult.Moving;
            loaded = true;
        }
        else if (fileBad && root)
        {
            fileBad = new AlarmBook().Read(folder, time, cancellationToken) is TailResult.Broken or TailResult.Moving;
        }

        facts.Begin();
        TailResult log = tail.Read((line, fresh) => facts.Take(line, fresh, time.GetUtcNow(), book.Latest), cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        LiveState? state = root ? live.ReadState() : null;
        JudgeLive(state, root && live.Problem.Length > 0, now);

        bool missing = log == TailResult.Missing && (facts.SawLog || state is { Stopped: false } && state.Started <= now - Settle);
        bool changing = log == TailResult.Moving || missing;
        changes = changing ? Math.Min(2, changes + 1) : 0;
        if (!changing || changes >= 2)
        {
            Condition(Alarm.Damaged, log == TailResult.Broken || changes >= 2 ? 1 : 0, now);
        }

        JudgeRefusals(log, now);
        long failures = facts.MoreFailures();
        if (failures > 0 || log == TailResult.Whole)
        {
            Condition(Alarm.Version, failures, now);
        }

        JudgeEvents(state, log, now);

        return root;
    }

    private void JudgeLive(LiveState? state, bool broken, DateTimeOffset now)
    {
        bool bad = broken || state is not null && (state.Started > state.Time || state.Time > now + Settle);
        bool late = time.GetElapsedTime(started) >= Settle;
        bool stale = !bad && state is { Stopped: false } && now - state.Time >= Settle;
        bool absent = !bad && (state is { Stopped: true } || state is null && (facts.Stopped || late && lastLive is null));
        Condition(Alarm.Live, bad ? 1 : 0, now);
        Condition(Alarm.Down, absent ? 1 : 0, now);
        Condition(Alarm.Hung, stale || state is null && !bad && lastLive is { Stopped: false } && now - lastLive.Time >= Settle ? 1 : 0, now);
        if (state is null || state.Stopped || stale || bad)
        {
            return;
        }

        bool newRun = lastLive?.Started != state.Started;
        bool sawReply = facts.Answer != lastAnswer;
        if (newRun)
        {
            bool recent = Answers(state.Minute) > 0 && !(facts.Answer >= state.Time.AddMinutes(-1));
            waitingForLog = recent ? now : null;
        }
        else if (sawReply)
        {
            waitingForLog = null;
        }
        else if (lastLive is not null && Answers(state.All) > Answers(lastLive.All))
        {
            waitingForLog ??= lastLive.Time;
        }

        bool quiet = waitingForLog is { } since && now - since >= AlarmFacts.QuietTime;
        Alarm? knownQuiet = book.Latest.GetValueOrDefault(Alarm.Quiet);
        if (quiet || knownQuiet is { Open: true } && (sawReply && !newRun || facts.Answer >= knownQuiet.Since || state.Started > knownQuiet.Since))
        {
            Condition(Alarm.Quiet, quiet ? 1 : 0, now);
        }

        lastAnswer = facts.Answer;
        lastLive = state;
    }

    private static long Answers(LiveCount count) => count.Requests - count.Refused - count.Failed;

    private void JudgeRefusals(TailResult log, DateTimeOffset now)
    {
        for (int kind = 0; kind < 3; kind++)
        {
            int key = Alarm.Keys - kind;
            long recent = facts.Refusals(kind, now);
            Alarm? old = book.Latest.GetValueOrDefault(key);
            AlarmFacts.Hit? hit = facts.Hits.GetValueOrDefault(key);
            if (recent == 0)
            {
                if (log == TailResult.Whole)
                {
                    Condition(key, 0, now);
                }
            }
            else if (old is not { Open: true })
            {
                Update(old, new(key, now, now, recent, 0, null, hit?.Mark ?? old?.Mark ?? ""));
            }
            else if (hit is not null)
            {
                Update(old, old with { Count = old.Count + hit.Count, Last = Max(old.Last, hit.Last), Mark = hit.Mark });
            }
        }
    }

    private void JudgeEvents(LiveState? state, TailResult log, DateTimeOffset now)
    {
        foreach ((int key, AlarmFacts.Hit hit) in facts.Hits.Where(static one => one.Key > 0 || one.Key == Alarm.Unknown))
        {
            Alarm? old = book.Latest.GetValueOrDefault(key);
            Alarm next = old is { Open: true }
                ? old with { Last = Max(old.Last, hit.Last), Count = old.Count + hit.Count, Mark = hit.Mark }
                : new(key, hit.First, hit.Last, hit.Count, 0, null, hit.Mark);
            Update(old, next);
        }

        int health = Events.NotHealthy.Number;
        Alarm? current = book.Latest.GetValueOrDefault(health);
        bool liveKnows = state is { Stopped: false } && state.Started <= state.Time && state.Time <= now + Settle && now - state.Time < Settle;
        if (liveKnows && state is { Healthy: false } && current is not { Open: true })
        {
            Condition(health, 1, now);
        }

        foreach (Alarm alarm in book.Latest.Values.Where(static one => one.Open && (one.Key > 0 || one.Key == Alarm.Unknown)).ToArray())
        {
            bool over = alarm.Key == health
                ? liveKnows && state is { Healthy: true } && state.Time >= alarm.Last || facts.Healthy >= alarm.Last
                : log == TailResult.Whole && now - alarm.Last >= Past;
            if (over)
            {
                Change(alarm with { Ended = now }, Events.AlarmEnded);
            }
        }
    }

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private void Condition(int key, long count, DateTimeOffset now, bool tell = true)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (count == 0)
        {
            if (old is { Open: true })
            {
                Change(old with { Ended = now }, Events.AlarmEnded, tell);
            }

            return;
        }

        if (old is not { Open: true })
        {
            Update(old, new(key, now, now, count, 0, null, old?.Mark ?? ""), tell);
        }
        else if (count > old.Count)
        {
            Update(old, old with { Count = count, Last = now }, tell);
        }
    }

    private void Update(Alarm? old, Alarm alarm, bool tell = true)
    {
        if (old is not { Open: true })
        {
            Change(alarm with { Told = alarm.Count }, Events.AlarmOpened, tell);
        }
        else if (alarm.Count >= old.Told * 2.0 && alarm.Count - old.Told >= 10)
        {
            Change(alarm with { Told = alarm.Count }, Events.AlarmWorse, tell);
        }
        else
        {
            Change(alarm, Events.AlarmCounted, tell: false);
        }
    }

    private void Change(Alarm alarm, EventKind kind, bool tell = true)
    {
        book.Keep(alarm);
        dirty[alarm.Key] = (alarm, kind);
        if (tell)
        {
            string prefix = kind == Events.AlarmWorse ? "The problem became worse. " : "";
            notices.Add(prefix + alarm.Text(time.LocalTimeZone));
        }
    }

    private bool Save()
    {
        file ??= new FileEventLog(Path.Combine(folder, AlarmBook.Folder), version, time, null, static _ => { }, AlarmBook.Name);
        if (!file.CheckNow())
        {
            return false;
        }

        DateOnly today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        if (today != copied)
        {
            foreach (Alarm alarm in book.Latest.Values.Where(static one => one.Open))
            {
                dirty.TryAdd(alarm.Key, (alarm, Events.AlarmCounted));
            }
        }

        foreach ((Alarm alarm, EventKind kind) in dirty.Values.ToArray())
        {
            if (!file.WriteAlarm(AlarmBook.Entry(kind, alarm)))
            {
                return false;
            }

            dirty.Remove(alarm.Key);
        }

        copied = today;
        return true;
    }

    private static bool IsPrivate(string folder)
    {
        try
        {
            LogFile.CheckReadable(folder);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static (IReadOnlyList<string> Alarms, bool Damaged) Read(string folder, TimeProvider time, bool utc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(time);
        AlarmBook book = new();
        if (!IsPrivate(folder))
        {
            return ([], Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget is not null);
        }

        TailResult result = book.Read(folder, time, cancellationToken);
        TimeZoneInfo zone = utc ? TimeZoneInfo.Utc : time.LocalTimeZone;
        bool damaged = result is TailResult.Broken or TailResult.Moving || result == TailResult.Missing && book.Latest.Count > 0;
        return ([.. book.Newest().Select(one => one.Text(zone))], damaged);
    }
}
