using System.Globalization;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

public sealed class AlarmWatch : IAsyncDisposable
{
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AskAgain = TimeSpan.FromHours(1);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(30);
    private static readonly string[] NotLoaded = ["It is not known which alarms are open, because the saved alarms cannot be read."];
    private readonly string folder;
    private readonly string version;
    private readonly IAlarmWay screen;
    private readonly TimeProvider time;
    private long started;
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
    private long lastAnswerLines;
    private long lastFailedReplies;
    private DateTimeOffset? checkpoint;
    private DateTimeOffset? sign;
    private long signAt;
    private bool signSeen;
    private bool signNew;
    private DateTimeOffset? liveStop;
    private DateTimeOffset? seenStop;
    private long stopSeenAt;
    private long? lookedAt;
    private DateTimeOffset lookedWall;
    private long? wokeAt;
    private DateTimeOffset jumpedAt;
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
            Condition(Alarm.File, written ? Verdict.Over : Verdict.Problem, now, note: fileBad ? "damaged" : "");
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
            Condition(Alarm.Screen, Verdict.Problem, now, tell: false);
        }

        if (written && dirty.Count + ended.Count > 0 && !await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            written = false;
            Condition(Alarm.File, Verdict.Problem, now);
            if (!await ShowAsync(notices, cancellationToken).ConfigureAwait(false))
            {
                Condition(Alarm.Screen, Verdict.Problem, now, tell: false);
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
                Condition(Alarm.Dotnet, needed ? Verdict.Problem : Verdict.Over, now);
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
        DateTimeOffset now = time.GetUtcNow();
        bool setBack = false;
        if (lookedAt is { } previous)
        {
            TimeSpan passed = time.GetElapsedTime(previous), shown = now - lookedWall;
            setBack = shown < -ComputerClock.Slack || shown - passed < -ComputerClock.Slack;
            jumpedAt = shown - passed > ComputerClock.Slack ? now : jumpedAt;
            wokeAt = passed > Often + Settle || shown > Often + Settle ? time.GetTimestamp() : wokeAt;
        }

        if (root && !loaded)
        {
            setBack |= ReadCheckpoint(now);
        }

        if (setBack)
        {
            StartAnew(now);
        }

        if (root && (!loaded || fileBad))
        {
            Load(cancellationToken);
        }
        else if (firstRead)
        {
            startup = NotLoaded;
        }

        LiveState? state = root ? live.ReadState() : null;
        facts.Begin();
        DateTimeOffset? away = firstRead ? checkpoint ?? now.AddDays(-1) : null;
        TailResult log = tail.Read((line, fresh) => facts.Take(line, fresh, now, away, book.Latest), cancellationToken);
        firstRead = false;
        facts.Finish(now, away);

        signNew = false;
        bool lives = root && JudgeLive(state, now);
        JudgeClock(state, setBack, now);
        lookedWall = now;
        lookedAt = time.GetTimestamp();

        string problem = tail.Problem;
        if (log == TailResult.Missing && (facts.SawLog || lives && time.GetElapsedTime(started) >= Settle))
        {
            log = TailResult.Moving;
            problem = $"{LogFile.Name} is missing.";
        }

        Condition(Alarm.Damaged, log switch
        {
            TailResult.Broken => Verdict.Problem,
            TailResult.Moving when moving == problem => Verdict.Problem,
            TailResult.Whole => problem.Length > 0 ? Verdict.Problem : Verdict.Over,
            _ => Verdict.NotKnown,
        }, now, note: problem);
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
        JudgeEvents(lives ? state : null, log, now);

        return (root, now);
    }

    private void Load(CancellationToken cancellationToken)
    {
        AlarmBook saved = new();
        bool bad = saved.Read(folder, time, cancellationToken) is TailResult.Broken or TailResult.Moving;
        if (!loaded || !bad)
        {
            foreach (Alarm alarm in saved.Latest.Values.Where(one => !book.Latest.ContainsKey(one.Key)))
            {
                book.Keep(alarm);
            }

            startup = bad ? NotLoaded : OpenAlarms();
        }

        loaded = true;
        fileBad = bad;
    }

    private void StartAnew(DateTimeOffset now)
    {
        facts.StartAnew(now);
        book.PullBack(now);
        waitingForAnswers = waitingForFailures = liveStop = seenStop = null;
        started = signAt = time.GetTimestamp();
        wokeAt = lookedAt is null ? null : started;
        jumpedAt = now;
    }

    private void JudgeClock(LiveState? state, bool setBack, DateTimeOffset now)
    {
        bool lineAhead = facts.Ahead == true && book.Latest.GetValueOrDefault(Alarm.Clock)?.Mark != facts.AheadMark;
        bool ahead = setBack || lineAhead || state is not null && ComputerClock.IsAhead(state.Time, now);
        bool right = facts.Ahead == false || signNew;
        Condition(Alarm.Clock, ahead ? Verdict.Problem : right ? Verdict.Over : Verdict.NotKnown, now, mark: lineAhead ? facts.AheadMark : null);
    }

    private void LookForSign(LiveState state, DateTimeOffset now)
    {
        if (state.Time == sign)
        {
            return;
        }

        bool near = (now - state.Time).Duration() <= Settle;
        signSeen = lookedAt is not null && (near || state.Time > sign);
        signNew = signSeen;
        sign = state.Time;
        signAt = time.GetTimestamp();
    }

    private bool JudgeLive(LiveState? state, DateTimeOffset now)
    {
        bool bad = live.Problem.Length > 0;
        Condition(Alarm.Live, bad ? Verdict.Problem : state is null ? Verdict.NotKnown : Verdict.Over, now);
        if (state is not null)
        {
            LookForSign(state, now);
        }

        if (bad || wokeAt is { } wake && time.GetElapsedTime(wake) < Settle)
        {
            return false;
        }

        DateTimeOffset seen = state is null ? now : ComputerClock.NotAfter(state.Time, now);
        if (state is { Stopped: true } && !(facts.Started > seen))
        {
            liveStop ??= seen;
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

        bool running = state is { Stopped: false } && !(stopped >= seen) && !(facts.Crashed >= seen);
        bool silent = time.GetElapsedTime(signAt) >= Settle;
        bool lives = running && signSeen && !silent;
        if (running)
        {
            Condition(Alarm.Hung, silent ? Verdict.Problem : lives ? Verdict.Over : Verdict.NotKnown, silent ? seen : now);
            Condition(Alarm.Down, lives ? Verdict.Over : Verdict.NotKnown, now);
        }
        else if (stopped is { } stop)
        {
            if (now - stop >= StopGrace || time.GetElapsedTime(stopSeenAt) >= StopGrace)
            {
                Condition(Alarm.Down, Verdict.Problem, stop, note: "stopped");
                Condition(Alarm.Hung, Verdict.Over, now);
            }
        }
        else if (facts.Crashed is not null || (state is null || state is { Stopped: true } && facts.Started > seen)
            && time.GetElapsedTime(started) >= Settle && (lastLive is null || lastLive.Started < facts.Started)
            && (!facts.Started.HasValue || now - facts.Started >= Settle))
        {
            Condition(Alarm.Down, Verdict.Problem, now);
        }
        else if (state is null && lastLive is { Stopped: false } known && silent)
        {
            Condition(Alarm.Hung, Verdict.Problem, ComputerClock.NotAfter(known.Time, now));
        }

        if (!lives || state is null)
        {
            return false;
        }

        JudgeSilence(state, now);
        return true;
    }

    private void JudgeSilence(LiveState state, DateTimeOffset now)
    {
        bool newRun = lastLive?.Started != state.Started;
        bool sawReply = facts.AnswerLines != lastAnswerLines || facts.FailedReplies != lastFailedReplies;
        if (newRun)
        {
            waitingForAnswers = Answers(state.Minute) > 0 && !(facts.Answer >= now.AddMinutes(-1)) ? now : null;
            waitingForFailures = lastLive is not null && state.Minute.Failed > facts.RecentFailures(now) ? now : null;
        }
        else if (lastLive is not null)
        {
            if (facts.AnswerLines != lastAnswerLines)
            {
                waitingForAnswers = null;
            }
            else if (Answers(state.All) > Answers(lastLive.All))
            {
                waitingForAnswers ??= ComputerClock.NotAfter(lastLive.Time, now);
            }

            waitingForFailures = facts.FailedReplies != lastFailedReplies ? null
                : state.All.Failed > lastLive.All.Failed ? waitingForFailures ?? ComputerClock.NotAfter(lastLive.Time, now)
                : waitingForFailures;
        }

        if (facts.Lost.Count > 0)
        {
            waitingForAnswers = waitingForFailures = null;
        }

        bool quiet = now - waitingForAnswers >= AlarmFacts.QuietTime || now - waitingForFailures >= AlarmFacts.QuietTime;
        Alarm? known = book.Latest.GetValueOrDefault(Alarm.Quiet);
        bool replied = sawReply && !newRun || facts.Reply >= known?.Since || ComputerClock.NotAfter(state.Started, now) > known?.Since;
        Condition(Alarm.Quiet, quiet ? Verdict.Problem : replied ? Verdict.Over : Verdict.NotKnown, now);
        lastAnswerLines = facts.AnswerLines;
        lastFailedReplies = facts.FailedReplies;
        lastLive = state;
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
            if (log != TailResult.Whole)
            {
                if (old is { Open: true, LowSince: not null })
                {
                    Update(old, old with { LowSince = null });
                }

                continue;
            }

            AlarmFacts.Hit? hit = facts.TakeHit(key);
            if (old is not { Open: true })
            {
                AlarmSurge.Episode? pending = surge.Unfinished;
                if (pending is not null && (old is null || old.Ended < pending.Since))
                {
                    Update(old, new Alarm(key, pending.Since, pending.Last, Math.Max(pending.Count, hit?.Count ?? 0), 0, null, hit?.Mark ?? "")
                    {
                        Trigger = pending.Count, Baseline = pending.Baseline, LowSince = surge.LowSince,
                    });
                }
                else if (surge.Loud && (old is null || hit is not null))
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
            DateTimeOffset? low = !calm ? null : old.LowSince is { } since && since >= jumpedAt ? since : now;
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
                Condition(key, Verdict.Over, now);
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
            Condition(Alarm.Version, Verdict.Over, now);
        }
        else if (same && failures > 0)
        {
            Condition(Alarm.Version, Verdict.Problem, now, count: Math.Min(failures, Alarm.MaxCount));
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

        foreach ((int key, AlarmFacts.Hit hit) in facts.Hits)
        {
            CountEvent(key, hit, now);
        }

        int health = Events.NotHealthy.Number;
        if (state is { Healthy: false } && !(facts.Healthy >= ComputerClock.NotAfter(state.Time, now)))
        {
            Condition(health, Verdict.Problem, ComputerClock.NotAfter(state.Time, now));
        }

        foreach (Alarm alarm in book.Latest.Values.Where(static one => one.Open && (one.Key > 0 || one.Key == Alarm.Unknown)).ToArray())
        {
            TimeSpan watched = now - jumpedAt;
            bool over = alarm.Key switch
            {
                620 => state is { Healthy: true } && ComputerClock.NotAfter(state.Time, now) >= alarm.Last,
                907 => log == TailResult.Whole && facts.SpaceStart >= alarm.Last && now - facts.SpaceStart >= AlarmFacts.SpaceGrace && watched >= AlarmFacts.SpaceGrace,
                _ => Alarm.Expires(alarm.Key) && log == TailResult.Whole && now - alarm.Last >= Alarm.Remembered(alarm.Key) && watched >= Alarm.ShortMemory,
            };
            Condition(alarm.Key, over ? Verdict.Over : Verdict.NotKnown, now);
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

    private void Condition(int key, Verdict verdict, DateTimeOffset evidence, long count = 1, bool tell = true, string note = "", string? mark = null)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (verdict == Verdict.Over && old is { Open: true })
        {
            Change(old with { Ended = Max(old.Last, evidence) }, Events.AlarmEnded, tell);
        }
        else if (verdict == Verdict.Problem && old is not { Open: true })
        {
            Update(old, new Alarm(key, evidence, evidence, count, 0, null, mark ?? old?.Mark ?? "") { Note = note }, tell);
        }
        else if (verdict == Verdict.Problem && count > old?.Count)
        {
            Update(old, old with { Count = count, Last = Max(old.Last, evidence) }, tell);
        }
        else if (verdict == Verdict.Problem && old is { Open: true } && note.Length > 0 && note != old.Note)
        {
            Change(old with { Note = note, Last = Max(old.Last, evidence) }, Events.AlarmCounted, tell);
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

    private bool ReadCheckpoint(DateTimeOffset now)
    {
        try
        {
            using FileStream source = LogFile.OpenRead(CheckpointPath);
            if (source.Length > 4096)
            {
                return false;
            }

            using StreamReader reader = new(source);
            if (long.TryParse(reader.ReadLine(), CultureInfo.InvariantCulture, out long ticks) && ticks > 0 && ticks <= DateTimeOffset.MaxValue.Ticks)
            {
                checkpoint = new DateTimeOffset(ticks, TimeSpan.Zero);
            }

            gap = savedGap = reader.ReadLine() ?? "";
            if (checkpoint is { } last && ComputerClock.IsAhead(last, now))
            {
                checkpoint = null;
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }

        return false;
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
        TailResult result = book.Read(folder, time, cancellationToken);
        TimeZoneInfo zone = utc ? TimeZoneInfo.Utc : time.LocalTimeZone;
        bool damaged = result is TailResult.Broken or TailResult.Moving || result == TailResult.Missing && book.Latest.Count > 0;
        return ([.. book.Newest().Select(one => one.Text(zone))], damaged);
    }
}
