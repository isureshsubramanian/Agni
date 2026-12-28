using System.Globalization;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

public sealed class AlarmWatch : IAsyncDisposable
{
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AskAgain = TimeSpan.FromHours(1);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(30);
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
    private readonly Queue<Alarm> ended = [];
    private FileEventLog? file;
    private FileStream? only;
    private LiveState? lastLive;
    private DateTimeOffset? waitingForAnswers;
    private DateTimeOffset? waitingForFailures;
    private DateTimeOffset? lastAnswer;
    private long lastFailedReplies;
    private DateTimeOffset? checkpoint;
    private DateTimeOffset? liveStamp;
    private DateTimeOffset knownLiveTime;
    private DateTimeOffset? liveStop;
    private DateTimeOffset? seenStop;
    private long stopSeenAt;
    private long beatAt;
    private long? lookedAt;
    private DateTimeOffset lookedWall;
    private long? wokeAt;
    private string moving = "";
    private string gap = "";
    private string savedGap = "";
    private string[]? startup;
    private bool loaded;
    private bool fileBad;
    private bool firstRead = true;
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
        only = await Task.Run(OpenWatch, cancellationToken).ConfigureAwait(false);
        await screen.TellAsync("Watching the website for problems. Press Ctrl+C to stop watching.", cancellationToken).ConfigureAwait(false);
        using PeriodicTimer timer = new(Often, time);
        do
        {
            await PollAsync(cancellationToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private FileStream OpenWatch()
    {
        LogFile.MakeFolder(folder);
        string path = Path.Combine(folder, "watch.lock");
        try
        {
            return LogFile.OpenChecked(path, new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
            });
        }
        catch (IOException error) when (error is not LogProblemException && File.Exists(path))
        {
            throw new LogProblemException("This watch cannot start because another agniwatch watch already runs on this folder.", error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (file is not null)
            {
                await file.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (only is not null)
            {
                await only.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    internal async Task PollAsync(CancellationToken cancellationToken)
    {
        (bool root, DateTimeOffset now) = await Task.Run(() => Sample(cancellationToken), cancellationToken).ConfigureAwait(false);
        await AskDotnetAsync(now, cancellationToken).ConfigureAwait(false);
        bool written = root && !fileBad && await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (written || Directory.Exists(folder) || dirty.Count + ended.Count > 0)
        {
            Condition(Alarm.File, written ? 0 : 1, now, note: fileBad ? "damaged" : "");
        }
        bool shown = true;
        if (startup is not null)
        {
            shown = await ShowAsync(startup, cancellationToken).ConfigureAwait(false);
            startup = null;
        }

        shown &= await ShowAsync(notices, cancellationToken).ConfigureAwait(false);
        notices.Clear();
        if (shown && book.Latest.GetValueOrDefault(Alarm.Screen) is { Open: true } screenAlarm)
        {
            Alarm ended = screenAlarm with { Ended = Max(screenAlarm.Last, now) };
            shown = await ShowAsync(OpenAlarms(), cancellationToken).ConfigureAwait(false)
                && await screen.TellAsync(ended.Text(time.LocalTimeZone), cancellationToken).ConfigureAwait(false);
            if (shown)
            {
                Change(ended, Events.AlarmEnded, tell: false);
            }
        }

        if (!shown)
        {
            Condition(Alarm.Screen, 1, now, tell: false);
        }

        if (written && dirty.Count + ended.Count > 0 && !await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            written = false;
            Condition(Alarm.File, 1, now);
            if (!await ShowAsync(notices, cancellationToken).ConfigureAwait(false))
            {
                Condition(Alarm.Screen, 1, now, tell: false);
            }

            notices.Clear();
        }

        DateTimeOffset wall = time.GetUtcNow();
        if (written && shown && (checkpoint != wall || savedGap != gap))
        {
            await Task.Run(() => SaveCheckpoint(wall), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> ShowAsync(IEnumerable<string> messages, CancellationToken cancellationToken)
    {
        bool shown = true;
        foreach (string message in messages)
        {
            shown &= await screen.TellAsync(message, cancellationToken).ConfigureAwait(false);
        }

        return shown;
    }

    private string[] OpenAlarms()
    {
        string[] open = [.. book.Latest.Values.Where(static one => one.Open && one.Key != Alarm.Screen).OrderByDescending(static one => one.Last)
            .Select(one => "Still open. " + one.Text(time.LocalTimeZone))];
        return open.Length == 0 ? ["No alarms are open."] : open;
    }

    private async Task AskDotnetAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (asking is { IsCompleted: true } answered)
        {
            asking = null;
            if (answered.IsCompletedSuccessfully && await answered.ConfigureAwait(false) is { } needed)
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

    private (bool Root, DateTimeOffset Now) Sample(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool root = IsPrivate(folder);
        DateTimeOffset wall = time.GetUtcNow();
        LiveState? state = root ? live.ReadState() : null;
        bool badLive = root && live.Problem.Length > 0 || state is not null && state.Started > state.Time;
        if (!badLive && state is not null)
        {
            knownLiveTime = Max(knownLiveTime, state.Time);
        }

        DateTimeOffset now = Max(wall, knownLiveTime);
        if (!loaded && root)
        {
            ReadCheckpoint(now);
            fileBad = book.Read(folder, time, now, cancellationToken) is TailResult.Broken or TailResult.Moving;
            loaded = true;
        }
        else if (fileBad && root)
        {
            fileBad = new AlarmBook().Read(folder, time, now, cancellationToken) is TailResult.Broken or TailResult.Moving;
        }

        if (firstRead)
        {
            startup = OpenAlarms();
        }

        facts.Begin();
        DateTimeOffset? away = firstRead ? checkpoint ?? wall.AddDays(-1) : null;
        TailResult log = tail.Read((line, fresh) => facts.Take(line, fresh, wall, away, book.Latest), cancellationToken);
        firstRead = false;
        if (facts.Newest is { } newest)
        {
            now = Max(now, newest);
        }

        Condition(Alarm.Clock, now - wall > Settle ? 1 : 0, wall);
        facts.Finish(now, away);

        if (lookedAt is { } previous && (time.GetElapsedTime(previous) > Often + Settle || wall - lookedWall > Often + Settle))
        {
            wokeAt = time.GetTimestamp();
        }

        lookedWall = wall;
        lookedAt = time.GetTimestamp();
        bool awake = wokeAt is not { } wake || time.GetElapsedTime(wake) >= Settle;
        bool liveKnows = JudgeLive(state, badLive, awake, wall, now);

        string problem = tail.Problem;
        if (log == TailResult.Missing && (facts.SawLog || state is { Stopped: false } && wall - state.Started >= Settle))
        {
            log = TailResult.Moving;
            problem = $"{LogFile.Name} is missing.";
        }

        if (log == TailResult.Broken || log == TailResult.Moving && moving == problem)
        {
            Condition(Alarm.Damaged, 1, now, note: problem);
        }
        else if (log is TailResult.Whole)
        {
            Condition(Alarm.Damaged, problem.Length > 0 ? 1 : 0, now, note: problem);
        }

        moving = log == TailResult.Moving ? problem : "";
        if (tail.Gap.Length > 0 && tail.Gap != gap)
        {
            gap = tail.Gap;
            notices.Add(Reader.LogReading.MissingBeginning);
        }

        foreach (long lost in facts.Lost)
        {
            notices.Add(FormattableString.Invariant($"{lost} events were lost while the security log could not be written."));
        }

        JudgeRefusals(log, now);
        JudgeVersion(log, now);
        JudgeEvents(liveKnows ? state : null, log, now);

        return (root, now);
    }

    private bool JudgeLive(LiveState? state, bool bad, bool awake, DateTimeOffset wall, DateTimeOffset now)
    {
        if (bad || state is not null)
        {
            Condition(Alarm.Live, bad ? 1 : 0, now);
        }

        if (bad || !awake)
        {
            return false;
        }

        if (state is not null && state.Time != liveStamp)
        {
            liveStamp = state.Time;
            beatAt = time.GetTimestamp();
        }

        if (state is { Stopped: true } && !(facts.Started > state.Time))
        {
            liveStop ??= state.Time;
        }
        else if (state is not null || facts.Started > liveStop)
        {
            liveStop = null;
        }

        DateTimeOffset? stopped = facts.Stopped ?? liveStop;
        if (stopped != seenStop)
        {
            seenStop = stopped;
            stopSeenAt = time.GetTimestamp();
        }

        bool running = state is { Stopped: false } && !(stopped >= state.Time) && !(facts.Crashed >= state.Time);
        bool stale = running && (wall - state!.Time >= Settle || state.Time > wall && time.GetElapsedTime(beatAt) >= Settle);
        if (running)
        {
            Condition(Alarm.Hung, stale ? 1 : 0, now, evidence: state!.Time);
            if (!stale)
            {
                Condition(Alarm.Down, 0, now);
            }
        }
        else if (stopped is { } stop)
        {
            if (wall - stop >= StopGrace || time.GetElapsedTime(stopSeenAt) >= StopGrace)
            {
                Condition(Alarm.Down, 1, now, note: "stopped", evidence: stop);
                Condition(Alarm.Hung, 0, now);
            }
        }
        else if (facts.Crashed is not null || (state is null || state is { Stopped: true } && facts.Started > state.Time)
            && time.GetElapsedTime(started) >= Settle && (lastLive is null || lastLive.Started < facts.Started)
            && (!facts.Started.HasValue || wall - facts.Started >= Settle))
        {
            Condition(Alarm.Down, 1, now);
        }
        else if (state is null && lastLive is { Stopped: false } known && wall - known.Time >= Settle)
        {
            Condition(Alarm.Hung, 1, now, evidence: known.Time);
        }

        if (!running || stale || state is null)
        {
            return false;
        }

        bool newRun = lastLive?.Started != state.Started;
        bool sawReply = facts.Answer != lastAnswer || facts.FailedReplies != lastFailedReplies;
        if (newRun)
        {
            waitingForAnswers = Answers(state.Minute) > 0 && !(facts.Answer >= state.Time.AddMinutes(-1)) ? now : null;
            waitingForFailures = lastLive is not null && state.Minute.Failed > facts.RecentFailures(state.Time) ? now : null;
        }
        else if (lastLive is not null)
        {
            if (facts.Answer != lastAnswer)
            {
                waitingForAnswers = null;
            }
            else if (Answers(state.All) > Answers(lastLive.All))
            {
                waitingForAnswers ??= lastLive.Time;
            }

            waitingForFailures = facts.FailedReplies != lastFailedReplies ? null
                : state.All.Failed > lastLive.All.Failed ? waitingForFailures ?? lastLive.Time
                : waitingForFailures;
        }

        if (facts.Lost.Count > 0)
        {
            waitingForAnswers = waitingForFailures = null;
        }

        bool quiet = now - waitingForAnswers >= AlarmFacts.QuietTime || now - waitingForFailures >= AlarmFacts.QuietTime;
        Alarm? knownQuiet = book.Latest.GetValueOrDefault(Alarm.Quiet);
        if (quiet || knownQuiet is { Open: true } && (sawReply && !newRun || facts.Answer >= knownQuiet.Since
            || facts.Failure >= knownQuiet.Since || state.Started > knownQuiet.Since))
        {
            Condition(Alarm.Quiet, quiet ? 1 : 0, now);
        }

        lastAnswer = facts.Answer;
        lastFailedReplies = facts.FailedReplies;
        lastLive = state;
        return true;
    }

    private static long Answers(LiveCount count) => count.Requests - count.Refused - count.Failed;

    private void JudgeRefusals(TailResult log, DateTimeOffset now)
    {
        foreach ((int key, AlarmSurge.Episode episode) in facts.Past)
        {
            if (!book.Latest.TryGetValue(key, out Alarm? existing) || existing.Last < episode.Since && !existing.Open)
            {
                Change(new Alarm(key, episode.Since, episode.Last, episode.Count, episode.Count, episode.Last, "") { Note = "past" }, Events.AlarmEnded);
            }
        }

        for (int kind = 0; kind < facts.Surges.Length; kind++)
        {
            int key = Alarm.SurgeKeys[kind];
            AlarmSurge surge = facts.Surges[kind];
            Alarm? old = book.Latest.GetValueOrDefault(key);
            AlarmFacts.Hit? hit = facts.Hits.GetValueOrDefault(key);
            if (old is not { Open: true })
            {
                AlarmSurge.Episode? pending = surge.Unfinished;
                if (pending is not null && log == TailResult.Whole && (old is null || old.Ended < pending.Since))
                {
                    Update(old, new Alarm(key, pending.Since, pending.Last, Math.Max(pending.Count, hit?.Count ?? 0), 0, null, hit?.Mark ?? "")
                    {
                        Trigger = pending.Count, Baseline = pending.Baseline, LowSince = surge.LowSince,
                    });
                }
                else if (surge.Loud && log is TailResult.Whole && (old is null || hit is not null))
                {
                    long count = Math.Min(Alarm.MaxCount, surge.Recent);
                    Update(old, new Alarm(key, now, now, count, 0, null, hit?.Mark ?? "")
                    {
                        Trigger = count, Baseline = surge.Before,
                    });
                }

                continue;
            }

            long trigger = old.Trigger > 0 ? old.Trigger : old.Told;
            bool calm = surge.Recent < AlarmSurge.Always && (surge.Recent * 2 < trigger
                || now - old.Since >= TimeSpan.FromHours(1) && !AlarmSurge.Opens(surge.Recent, (long)old.Baseline));
            DateTimeOffset? low = log != TailResult.Whole || !calm ? null : old.LowSince ?? now;
            if (hit is not null || old.LowSince != low)
            {
                Update(old, old with
                {
                    Count = hit is null ? old.Count : Alarm.Add(old.Count, hit.Count),
                    Last = hit is null ? old.Last : Max(old.Last, hit.Last), Mark = hit?.Mark ?? old.Mark, LowSince = low, Trigger = trigger,
                });
            }

            if (now - low >= TimeSpan.FromSeconds(AlarmSurge.Window))
            {
                Condition(key, 0, now);
            }
        }
    }

    private void JudgeVersion(TailResult log, DateTimeOffset now)
    {
        if (log != TailResult.Whole || facts.Current is not { } run)
        {
            return;
        }

        Alarm? old = book.Latest.GetValueOrDefault(Alarm.Version);
        long failures = facts.MoreFailures();
        if (old is not { Open: true })
        {
            if (failures > 0 && (old is null || old.Note != run.Id
                || failures > old.Count && AlarmFacts.Worse(run.RecentRate, old.Baseline)))
            {
                Update(old, new Alarm(Alarm.Version, now, now, Math.Min(failures, Alarm.MaxCount), 0, null, "")
                {
                    Note = run.Id, Baseline = facts.Baseline,
                });
            }

            return;
        }

        if (old.Note.Length == 0)
        {
            old = old with { Note = run.Id, Baseline = facts.Baseline };
            Change(old, Events.AlarmCounted, tell: false);
        }

        bool same = old.Note == run.Id;
        bool recovered = same ? run.Requests >= 200 && !AlarmFacts.Worse(run.RecentRate, old.Baseline)
            : run.Requests >= 50 && !AlarmFacts.Worse(run.Rate, old.Baseline);
        if (recovered)
        {
            Condition(Alarm.Version, 0, now);
        }
        else if (same && failures > 0)
        {
            Condition(Alarm.Version, Math.Min(failures, Alarm.MaxCount), now);
        }
    }

    private void JudgeEvents(LiveState? state, TailResult log, DateTimeOffset now)
    {
        foreach ((int key, AlarmFacts.Hit? hit, DateTimeOffset at, string mark) in facts.Ends)
        {
            if (hit is not null)
            {
                CountEvent(key, hit, now);
            }

            if (book.Latest.GetValueOrDefault(key) is { Open: true } old)
            {
                Change(old with { Ended = Max(old.Last, at), Mark = mark }, Events.AlarmEnded);
            }
        }

        foreach ((int key, AlarmFacts.Hit hit) in facts.Hits.Where(static one => one.Key > 0 || one.Key == Alarm.Unknown))
        {
            CountEvent(key, hit, now);
        }

        int health = Events.NotHealthy.Number;
        if (state is { Healthy: false } && !(facts.Healthy >= state.Time))
        {
            Condition(health, 1, now, evidence: state.Time);
        }

        foreach (Alarm alarm in book.Latest.Values.Where(static one => one.Open && (one.Key > 0 || one.Key == Alarm.Unknown)).ToArray())
        {
            bool over = alarm.Key switch
            {
                620 => state is { Healthy: true } && state.Time >= alarm.Last,
                907 => log == TailResult.Whole && facts.SpaceStart >= alarm.Last && now - facts.SpaceStart >= AlarmFacts.SpaceGrace,
                _ => Alarm.Expires(alarm.Key) && log == TailResult.Whole && now - alarm.Last
                    >= Alarm.Remembered(alarm.Key),
            };
            if (over)
            {
                Condition(alarm.Key, 0, now);
            }
        }
    }

    private void CountEvent(int key, AlarmFacts.Hit hit, DateTimeOffset now)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (old is not { Open: true } && Alarm.Expires(key) && now - hit.Last >= Alarm.Remembered(key))
        {
            Change(new Alarm(key, hit.First, hit.Last, hit.Count, hit.Count, hit.Last, hit.Mark) { Note = "past" }, Events.AlarmEnded);
            return;
        }

        Alarm next = old is { Open: true }
            ? old with { Last = Max(old.Last, hit.Last), Count = Alarm.Add(old.Count, hit.Count), Mark = hit.Mark }
            : new(key, hit.First, hit.Last, hit.Count, 0, null, hit.Mark);
        Update(old, next);
    }

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private void Condition(int key, long count, DateTimeOffset now, bool tell = true, string? note = null, DateTimeOffset? evidence = null)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (count == 0)
        {
            if (old is { Open: true })
            {
                Change(old with { Ended = Max(old.Last, now) }, Events.AlarmEnded, tell);
            }

            return;
        }

        if (old is not { Open: true })
        {
            DateTimeOffset at = evidence ?? now;
            Update(old, new Alarm(key, at, at, count, 0, null, old?.Mark ?? "") { Note = note ?? "" }, tell);
        }
        else if (count > old.Count)
        {
            Update(old, old with { Count = count, Last = Max(old.Last, now) }, tell);
        }
        else if (note is not null && note != old.Note)
        {
            Change(old with { Note = note, Last = Max(old.Last, evidence ?? now) }, Events.AlarmCounted, tell);
        }
    }

    private void Update(Alarm? old, Alarm alarm, bool tell = true)
    {
        if (old is not { Open: true })
        {
            Change(alarm with { Told = alarm.Count }, Events.AlarmOpened, tell);
        }
        else if (alarm.Count >= old.Told * 2.0 && alarm.Count - old.Told >= 10
            || alarm.Key == Events.TrapUsed.Number && alarm.Last - old.Last >= TimeSpan.FromMinutes(1))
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
        if (kind == Events.AlarmEnded)
        {
            dirty.Remove(alarm.Key);
            ended.Enqueue(alarm);
        }
        else
        {
            dirty[alarm.Key] = (alarm, kind);
        }

        if (tell)
        {
            string prefix = kind == Events.AlarmWorse ? "The problem became worse. " : "";
            notices.Add(prefix + alarm.Text(time.LocalTimeZone));
        }
    }

    private bool Save(CancellationToken cancellationToken)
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

        while (ended.TryPeek(out Alarm? alarm))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.WriteAlarm(AlarmBook.Entry(Events.AlarmEnded, alarm)))
            {
                return false;
            }

            ended.Dequeue();
        }

        foreach ((Alarm alarm, EventKind kind) in dirty.Values.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.WriteAlarm(AlarmBook.Entry(kind, alarm)))
            {
                return false;
            }

            dirty.Remove(alarm.Key);
        }

        copied = today;
        return true;
    }

    private string CheckpointPath => Path.Combine(folder, AlarmBook.Folder, "watch.state");

    private void ReadCheckpoint(DateTimeOffset now)
    {
        try
        {
            using FileStream source = LogFile.OpenRead(CheckpointPath);
            if (source.Length > 4096)
            {
                return;
            }

            using StreamReader reader = new(source);
            if (long.TryParse(reader.ReadLine(), CultureInfo.InvariantCulture, out long ticks) && ticks > 0 && ticks <= now.UtcTicks)
            {
                checkpoint = new DateTimeOffset(ticks, TimeSpan.Zero);
            }

            gap = savedGap = reader.ReadLine() ?? "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveCheckpoint(DateTimeOffset now)
    {
        string path = CheckpointPath, next = path + ".next";
        try
        {
            File.Delete(next);
            using (FileStream source = LogFile.CreatePrivate(next, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write }))
            using (StreamWriter writer = new(source))
            {
                writer.WriteLine(now.UtcTicks.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine(gap);
            }

            File.Move(next, path, overwrite: true);
            checkpoint = now;
            savedGap = gap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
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

        TailResult result = book.Read(folder, time, time.GetUtcNow(), cancellationToken);
        TimeZoneInfo zone = utc ? TimeZoneInfo.Utc : time.LocalTimeZone;
        bool damaged = result is TailResult.Broken or TailResult.Moving || result == TailResult.Missing && book.Latest.Count > 0;
        return ([.. book.Newest().Select(one => one.Text(zone))], damaged);
    }
}
