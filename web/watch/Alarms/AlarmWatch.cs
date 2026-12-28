using System.Globalization;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

public sealed class AlarmWatch : IAsyncDisposable
{
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestAnswer = TimeSpan.FromSeconds(10);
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
    private long? lifeAt;
    private DateTimeOffset lifeSeen;
    private bool lifeOnlyInLog;
    private readonly HashSet<int> fresh = [];
    private bool? needsDotnet;
    private AlarmFacts.Run? wellRun;
    private long wellFrom;
    private DateTimeOffset? liveStop;
    private DateTimeOffset? seenStop;
    private long stopSeenAt;
    private long? lookedAt;
    private DateTimeOffset lookedWall;
    private long? wokeAt;
    private DateTimeOffset? signAtWake;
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
        await Task.Run(OpenWatch, cancellationToken).ConfigureAwait(false);
        await screen.TellAsync("Watching the website for problems. Press Ctrl+C to stop watching.", cancellationToken).ConfigureAwait(false);
        using PeriodicTimer timer = new(Often, time);
        do
        {
            await PollAsync(cancellationToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private void OpenWatch()
    {
        only = TryLock() ?? throw new LogProblemException("This watch cannot start because another agniwatch watch already runs on this folder.");
        AlarmClosing.Clear(Alarms);
    }

    private FileStream? TryLock()
    {
        LogFile.CheckReadable(folder);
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
            return null;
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
        await AskDotnetAsync(cancellationToken).ConfigureAwait(false);
        (bool root, Look look) = await Task.Run(() => Sample(cancellationToken), cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = look.Now;
        (Guid Id, CloseReply Reply)[] replies = root ? await Task.Run(() => CloseAsked(look), cancellationToken).ConfigureAwait(false) : [];
        bool written = root && !fileBad && await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (written || Directory.Exists(folder) || dirty.Count + ended.Count > 0)
        {
            Judge(Alarm.File, new Look(now) { Saved = written, NotSaved = written ? null : new(now, fileBad ? "damaged" : "") });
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
            Alarm over = screenAlarm with { Ended = Max(screenAlarm.Last, now) };
            shown = await ShowAsync(OpenAlarms(), cancellationToken).ConfigureAwait(false)
                && await screen.TellAsync(over.Text(time.LocalTimeZone), cancellationToken).ConfigureAwait(false);
        }

        Judge(Alarm.Screen, new Look(now) { Shown = shown, NotShown = shown ? null : new(now) }, tell: false);

        if (written && dirty.Count + ended.Count > 0 && !await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            written = false;
            Judge(Alarm.File, new Look(now) { NotSaved = new(now) });
            bool seen = await ShowAsync(notices, cancellationToken).ConfigureAwait(false);
            Judge(Alarm.Screen, new Look(now) { NotShown = seen ? null : new(now) }, tell: false);
            notices.Clear();
        }

        await Task.Run(() => TellClosed(replies, written), cancellationToken).ConfigureAwait(false);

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

    private async Task AskDotnetAsync(CancellationToken cancellationToken)
    {
        needsDotnet = null;
        if (asking is { IsCompleted: true } answered)
        {
            asking = null;
            needsDotnet = answered.IsCompletedSuccessfully ? await answered.ConfigureAwait(false) : null;
            _ = answered.Exception;
        }

        if (dotnet is not null && asking is null && (askedAt is not { } last || time.GetElapsedTime(last) >= AskAgain))
        {
            askedAt = time.GetTimestamp();
            asking = dotnet(cancellationToken);
        }
    }

    private (bool Root, Look Look) Sample(CancellationToken cancellationToken)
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
            if ((passed > Often + Settle || shown > Often + Settle) && (wokeAt is null || sign != signAtWake))
            {
                wokeAt = time.GetTimestamp();
                signAtWake = sign;
            }
        }
        else
        {
            jumpedAt = now;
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

        string problem = tail.Problem;
        signNew = false;
        fresh.Clear();
        Look look = new(now)
        {
            LogWhole = log == TailResult.Whole, Watched = now - jumpedAt,
            OldDotnet = needsDotnet == true ? new(now) : null, SafeDotnet = needsDotnet == false,
        };
        bool lives = root && JudgeLive(state, look);
        JudgeClock(state, setBack, look);
        lookedWall = now;
        lookedAt = time.GetTimestamp();
        if (log == TailResult.Missing && (facts.SawLog || lives && time.GetElapsedTime(started) >= Settle))
        {
            log = TailResult.Moving;
            problem = $"{LogFile.Name} is missing.";
        }

        look.LogProblem = log == TailResult.Missing ? $"{LogFile.Name} is missing." : problem;
        look.LogTrouble = problem.Length > 0 && (log != TailResult.Moving || moving == problem) ? new(now, problem) : null;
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

        JudgeRefusals(look);
        JudgeVersion(look);
        JudgeEvents(now);
        foreach (int key in AlarmRules.Keys.Union(book.Latest.Values.Where(static one => one.Open).Select(static one => one.Key)).ToArray())
        {
            Judge(key, look);
        }

        return (root, look);
    }

    private void Judge(int key, Look look, bool tell = true)
    {
        AlarmRule rule = AlarmRules.Of(key);
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (rule.Opens(look) is { } found)
        {
            if (old is not { Open: true })
            {
                Update(old, new Alarm(key, found.At, found.At, 1, 0, null, found.Mark.Length > 0 ? found.Mark : old?.Mark ?? "") { Note = found.Note }, tell);
            }
            else if (found.Note.Length > 0 && found.Note != old.Note)
            {
                Change(old with { Note = found.Note, Last = Max(old.Last, found.At) }, Events.AlarmCounted, tell);
            }
            else if (rule.Memory is not null && found.At - old.Last >= Idle)
            {
                Change(old with { Last = found.At }, Events.AlarmCounted, tell: false);
            }
        }
        else if (old is { Open: true } && !fresh.Contains(key) && rule.IsOver(look, old))
        {
            Change(old with { Ended = Max(old.Last, look.Now) }, Events.AlarmEnded, tell);
        }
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
        lifeAt = lifeAt is null ? null : started;
        lifeSeen = ComputerClock.NotAfter(lifeSeen, now);
        wokeAt = lookedAt is null ? null : started;
        signAtWake = sign;
        jumpedAt = now;
    }

    private void JudgeClock(LiveState? state, bool setBack, Look look)
    {
        bool lineAhead = facts.Ahead == true && book.Latest.GetValueOrDefault(Alarm.Clock)?.Mark != facts.AheadMark;
        bool ahead = setBack || lineAhead || state is not null && ComputerClock.IsAhead(state.Time, look.Now);
        look.ClockBack = ahead ? new(look.Now, Mark: lineAhead ? facts.AheadMark : "") : null;
        look.TimesFit = facts.Ahead == false || signNew;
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

    private bool JudgeLive(LiveState? state, Look look)
    {
        DateTimeOffset now = look.Now;
        bool bad = live.Problem.Length > 0;
        look.LiveTrouble = bad ? new(now) : null;
        look.LiveRead = state is not null;
        if (state is not null)
        {
            LookForSign(state, now);
            look.StillUnlogged = StillUnlogged(state, now);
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
        look.Life = facts.Life || running && signNew;
        if (look.Life)
        {
            lifeAt = time.GetTimestamp();
            lifeSeen = now;
            lifeOnlyInLog = !signNew;
        }

        if (wokeAt is { } wake && time.GetElapsedTime(wake) < Settle)
        {
            return false;
        }

        bool silent = time.GetElapsedTime(signAt) >= Settle;
        TimeSpan? sinceLife = lifeAt is { } last ? time.GetElapsedTime(last) : null;
        if (running)
        {
            look.Silent = silent && !(sinceLife < Settle) ? new(seen) : null;
        }
        else if (stopped is { } stop)
        {
            look.Ended = now - stop >= StopGrace || time.GetElapsedTime(stopSeenAt) >= StopGrace;
            look.Gone = look.Ended ? new(stop, "stopped") : null;
        }
        else if (facts.Crashed is not null)
        {
            look.Ended = true;
            look.Gone = new(now);
        }
        else if (!bad && sinceLife is not null)
        {
            look.Silent = sinceLife >= (lifeOnlyInLog ? Idle : Settle) ? new(lifeSeen) : null;
        }
        else if (!bad && time.GetElapsedTime(started) >= Settle && (!facts.Started.HasValue || now - facts.Started >= Settle))
        {
            look.Gone = new(now);
        }

        if (state is null || !running || !signSeen || silent)
        {
            return false;
        }

        look.Sick = state.Healthy || facts.Healthy >= seen ? null : new(seen);
        look.Healthy = signNew && state.Healthy && state.Steps.Any(static step => step.Name == LiveStep.OwnVisit && step.Times > step.Refused);
        look.SwitchesRead = signNew && state.SwitchesRead == true;
        look.LogRoom = signNew && state.LogRoom == true;
        JudgeSilence(state, look);
        return true;
    }

    private void JudgeSilence(LiveState state, Look look)
    {
        DateTimeOffset now = look.Now;
        bool newRun = lastLive?.Started != state.Started;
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

        look.Unlogged = now - waitingForAnswers >= AlarmFacts.QuietTime || now - waitingForFailures >= AlarmFacts.QuietTime ? new(now) : null;
        lastAnswerLines = facts.AnswerLines;
        lastFailedReplies = facts.FailedReplies;
        lastLive = state;
    }

    private string StillUnlogged(LiveState state, DateTimeOffset now) =>
        !state.Stopped && (Answers(state.Minute) > 0 && !(facts.Answer >= now.AddSeconds(-70)) || state.Minute.Failed > 0 && facts.RecentFailures(now) == 0)
            ? "The website reported replies in the last minute, and the security log still does not show them." : "";

    private static long Answers(LiveCount count) => count.Requests - count.Refused - count.Failed;

    private void JudgeRefusals(Look look)
    {
        DateTimeOffset now = look.Now;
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
            if (!look.LogWhole)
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
        }
    }

    private void JudgeVersion(Look look)
    {
        if (!look.LogWhole || facts.Current is not { } run)
        {
            return;
        }

        Alarm? old = book.Latest.GetValueOrDefault(Alarm.Version);
        long failures = facts.MoreFailures();
        if (old is not { Open: true })
        {
            (wellRun, wellFrom) = (run, run.Requests);
            if (failures > 0 && (old is null || old.Note != run.Id
                || failures > old.Count && AlarmFacts.Worse(run.RecentRate, old.Baseline)))
            {
                Update(old, new Alarm(Alarm.Version, look.Now, look.Now, Math.Min(failures, Alarm.MaxCount), 0, null, "")
                {
                    Note = run.Id, Baseline = facts.Baseline,
                });
            }

            return;
        }

        bool same = old.Note == run.Id;
        if (same && wellRun != run)
        {
            (wellRun, wellFrom) = (run, run.Requests);
        }

        look.VersionWell = same ? run.Requests - wellFrom >= 200 && !AlarmFacts.Worse(run.RecentRate, old.Baseline)
            : run.Requests >= 50 && !AlarmFacts.Worse(run.Rate, old.Baseline);
        if (same && !look.VersionWell && failures > old.Count)
        {
            Update(old, old with { Count = Math.Min(failures, Alarm.MaxCount), Last = Max(old.Last, look.Now) });
        }
    }

    private void JudgeEvents(DateTimeOffset now)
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
    }

    private void CountEvent(int key, AlarmFacts.Hit hit, DateTimeOffset now)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        if (old is not { Open: true } && now - hit.Last >= AlarmRules.Of(key).Memory)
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
            fresh.Add(alarm.Key);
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
        file ??= new FileEventLog(Alarms, version, time, null, static _ => { }, AlarmBook.Name);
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

    private (Guid Id, CloseReply Reply)[] CloseAsked(Look look) =>
        [.. AlarmClosing.TakeAll(Alarms).Select(request => (request.Id, Close(request, look)))];

    private CloseReply Close(CloseRequest request, Look look)
    {
        AlarmRule rule = AlarmRules.Of(request.Key);
        Alarm? old = book.Latest.GetValueOrDefault(request.Key);
        string refused = fileBad ? "The saved alarms cannot be read. Run agniwatch alarms."
            : rule.ClosedAs.Length == 0 ? "This alarm cannot be closed by hand. It ends when the records show that the problem is over."
            : old is not { Open: true } ? "No such alarm is open."
            : rule.StillSeen(look);
        if (refused.Length > 0 || old is null)
        {
            return new(false, "Nothing was closed. " + refused);
        }

        if (request.Key == Alarm.Quiet)
        {
            waitingForAnswers = waitingForFailures = null;
        }

        Alarm closed = old with { Ended = Max(old.Last, look.Now), ClosedBy = request.Who, Reason = request.Why };
        Change(closed, Events.AlarmEnded);
        return new(true, closed.Text(time.LocalTimeZone));
    }

    private void TellClosed((Guid Id, CloseReply Reply)[] replies, bool written)
    {
        foreach ((Guid id, CloseReply reply) in replies)
        {
            try
            {
                AlarmClosing.Reply(Alarms, id, written || !reply.Done ? reply : new(false, reply.Text + " This could not be saved yet. The watcher tries again."));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                notices.Add("The answer to agniwatch alarms close could not be written.");
            }
        }
    }

    internal static async Task<CloseReply> CloseAsync(string folder, string version, CloseRequest request, TimeProvider time, CancellationToken cancellationToken)
    {
        await using AlarmWatch watch = new(folder, version, new NoScreen(), time);
        AlarmClosing.Ask(watch.Alarms, request);
        long begin = TimeProvider.System.GetTimestamp();
        while (true)
        {
            watch.only = watch.TryLock();
            if (AlarmClosing.ReplyTo(watch.Alarms, request.Id) is { } reply)
            {
                return reply;
            }

            if (watch.only is not null)
            {
                AlarmClosing.Withdraw(watch.Alarms, request.Id);
                return await Task.Run(() => watch.CloseAlone(request, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            if (TimeProvider.System.GetElapsedTime(begin) >= LongestAnswer && AlarmClosing.Withdraw(watch.Alarms, request.Id)
                || TimeProvider.System.GetElapsedTime(begin) >= 2 * LongestAnswer)
            {
                return new(false, "The running watcher did not answer in time. Run agniwatch alarms to see whether the alarm is still open.");
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private CloseReply CloseAlone(CloseRequest request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        Load(cancellationToken);
        TailResult log = tail.Read((line, isNew) => facts.Take(line, isNew, now, now, book.Latest), cancellationToken);
        LiveState? state = live.ReadState();
        Look look = new(now)
        {
            LogProblem = log == TailResult.Missing ? $"{LogFile.Name} is missing." : tail.Problem,
            StillUnlogged = state is null ? "" : StillUnlogged(state, now),
        };
        CloseReply reply = Close(request, look);
        return !reply.Done || Save(cancellationToken) ? reply : new(false, "Nothing was closed. The watcher's file, alarms/alarms.log, could not be written.");
    }

    private string Alarms => Path.Combine(folder, AlarmBook.Folder);

    private string CheckpointPath => Path.Combine(Alarms, "watch.state");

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

    private sealed class NoScreen : IAlarmWay
    {
        public ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken) => ValueTask.FromResult(true);
    }
}
