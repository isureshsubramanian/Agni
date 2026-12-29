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
    private readonly List<string> notices = [];
    private FileEventLog? file;
    private FileStream? only;
    private LiveState? waitingForReplies;
    private (DateTimeOffset Run, DateTimeOffset At, long Passed, long Refused)? ownVisits;
    private long waitingSince;
    private DateTimeOffset? checkpoint;
    private DateTimeOffset? sign;
    private DateTimeOffset? newestRun;
    private long signAt;
    private bool signSeen;
    private bool signNew;
    private long? lifeAt;
    private DateTimeOffset lifeSeen;
    private bool lifeOnlyInLog;
    private DateTimeOffset? liveStop;
    private DateTimeOffset? seenStop;
    private long stopSeenAt;
    private long? lookedAt;
    private DateTimeOffset lookedWall;
    private bool logVerified;
    private bool logAtLastLook;
    private long? wokeAt;
    private DateTimeOffset? signAtWake;
    private DateTimeOffset jumpedAt;
    private TimeSpan clockObserved;
    private string moving = "";
    private string gap = "";
    private string savedGap = "";
    private string[]? startup;
    private bool loaded;
    private bool fileBad;
    private bool retryHistory;
    private bool knownEmpty;
    private string savedMark = "";
    private bool firstRead = true;
    internal Func<CancellationToken, Task<RuntimeCheck?>>? CheckRuntime { get; init; }
    private Task<RuntimeCheck?>? asking;
    private long? askedAt;

    public AlarmWatch(string folder, string version, IAlarmWay screen, TimeProvider time, Func<CancellationToken, Task<bool?>>? dotnet = null)
    {
        if (dotnet is not null)
        {
            CheckRuntime = async stop => await dotnet(stop).ConfigureAwait(false) == true ? new RuntimeCheck(default, null) : null;
        }

        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(time);
        this.folder = Path.GetFullPath(folder);
        this.version = version;
        this.screen = screen;
        this.time = time;
        Alarms = Path.Combine(this.folder, AlarmBook.Folder);
        CheckpointPath = Path.Combine(Alarms, "watch.state");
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
        await using FileStream? heldLock = only;
        if (file is not null)
        {
            await file.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task PollAsync(CancellationToken cancellationToken)
    {
        RuntimeCheck? assessment = await AskDotnetAsync(cancellationToken).ConfigureAwait(false);
        var (now, replies, written) = await Task.Run(() => SampleAndSave(assessment, cancellationToken), cancellationToken).ConfigureAwait(false);

        bool shown = await ShowNoticesAsync(cancellationToken).ConfigureAwait(false);
        if (shown && book.Latest.GetValueOrDefault(Alarm.Screen) is { Open: true } screenAlarm)
        {
            Alarm over = screenAlarm with { Ended = Max(screenAlarm.Last, now) };
            shown = await ShowAsync(OpenAlarms(), cancellationToken).ConfigureAwait(false)
                && await screen.TellAsync(over.Text(time.LocalTimeZone), cancellationToken).ConfigureAwait(false);
        }

        Judge(Alarm.Screen, new Look(now) { Shown = shown, NotShown = shown ? null : new(now) }, tell: false);

        if (written && book.HasPending && !await Task.Run(() => Save(cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            written = false;
            retryHistory = true;
            Judge(Alarm.File, new Look(now) { NotSaved = new(now) });
            bool seen = await ShowNoticesAsync(cancellationToken).ConfigureAwait(false);
            Judge(Alarm.Screen, new Look(now) { NotShown = seen ? null : new(now) }, tell: false);
        }

        if (replies.Length > 0)
        {
            await Task.Run(() => TellClosed(replies, written), cancellationToken).ConfigureAwait(false);
        }

        DateTimeOffset wall = time.GetUtcNow();
        if (written && shown && (checkpoint != wall || savedGap != gap || savedMark != book.HistoryMark))
        {
            await Task.Run(() => SaveCheckpoint(wall), cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> ShowNoticesAsync(CancellationToken cancellationToken)
    {
        bool shown = startup is null || await ShowAsync(startup, cancellationToken).ConfigureAwait(false);
        startup = null;
        shown &= await ShowAsync(notices, cancellationToken).ConfigureAwait(false);
        notices.Clear();
        return shown;
    }

    private async ValueTask<bool> ShowAsync(IEnumerable<string> messages, CancellationToken cancellationToken)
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

    private async ValueTask<RuntimeCheck?> AskDotnetAsync(CancellationToken cancellationToken)
    {
        RuntimeCheck? result = null;
        if (asking is { IsCompleted: true } answered)
        {
            asking = null;
            result = answered.IsCompletedSuccessfully ? await answered.ConfigureAwait(false) : null;
            _ = answered.Exception;
        }

        if (CheckRuntime is not null && asking is null && (askedAt is not { } last || time.GetElapsedTime(last) >= AskAgain))
        {
            askedAt = time.GetTimestamp();
            asking = CheckRuntime(cancellationToken);
        }

        return result;
    }

    private (DateTimeOffset Now, (Guid Id, CloseReply Reply)[] Replies, bool Written) SampleAndSave(
        RuntimeCheck? assessment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool root = IsPrivate(folder);
        DateTimeOffset now = time.GetUtcNow();
        Look look = Sample(root, now, assessment, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var replies = root ? CloseAsked(look, cancellationToken) : [];
        cancellationToken.ThrowIfCancellationRequested();
        bool written = root && !fileBad && Save(cancellationToken);
        if (written)
        {
            knownEmpty = book.HistoryMark.Length == 0 && !book.Incomplete;
        }

        retryHistory = !written;
        if (written || Directory.Exists(folder) || book.HasPending)
        {
            string issue = fileBad && !knownEmpty ? "damaged" : book.Incomplete ? written ? "partial" : "pending" : "";
            Judge(Alarm.File, new Look(now)
            {
                Saved = written, HistoryRead = !book.Incomplete && !fileBad,
                NotSaved = written && !book.Incomplete ? null : new(now, issue),
            });
        }

        return (now, replies, written);
    }

    private Look Sample(bool root, DateTimeOffset now, RuntimeCheck? assessment, CancellationToken cancellationToken)
    {
        bool setBack = false;
        bool setForward = false;
        TimeSpan elapsed = TimeSpan.Zero;
        if (lookedAt is { } previous)
        {
            TimeSpan passed = time.GetElapsedTime(previous), shown = now - lookedWall;
            if (passed > TimeSpan.Zero && shown > TimeSpan.Zero && (shown - passed).Duration() <= ComputerClock.Slack)
            {
                elapsed = passed < shown ? passed : shown;
            }

            setBack = shown < -ComputerClock.Slack || shown - passed < -ComputerClock.Slack;
            setForward = shown - passed > ComputerClock.Slack;
            jumpedAt = setForward ? now : jumpedAt;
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

        if (root && (!loaded || fileBad || retryHistory))
        {
            bool opening = !loaded;
            Load(cancellationToken);
            if (opening && checkpoint is { } last && ComputerClock.IsAhead(last, now))
            {
                checkpoint = null;
                setBack = true;
            }
        }
        else if (firstRead)
        {
            startup = NotLoaded;
        }

        if (setBack)
        {
            StartAnew(now);
        }

        LiveState? state = root ? live.ReadState() : null;
        facts.Begin();
        DateTimeOffset? away = firstRead ? checkpoint ?? now.AddDays(-1) : null;
        TailResult log = tail.Read((line, fresh) => facts.Take(line, fresh, now, away, book.Latest), cancellationToken);
        firstRead = false;
        facts.Finish(now, away);

        string problem = tail.Problem;
        signNew = false;
        book.Fresh.Clear();
        Look look = new(now)
        {
            VerifiedLog = log == TailResult.Whole && tail.HasEntries && tail.Problem.Length == 0 && tail.Gap.Length == 0 && !fileBad,
            ClockJumped = facts.Ahead == true || setForward,
            LogWhole = log == TailResult.Whole,
            OldDotnet = assessment is { Result: null } ? new(now) : null,
        };
        bool lives = root && JudgeLive(state, look, assessment);
        JudgeSilence(lives ? state : null, look);
        JudgeClock(state, setBack, elapsed, look);
        if (log == TailResult.Missing && (facts.SawLog || lives && time.GetElapsedTime(started) >= Settle))
        {
            log = TailResult.Moving;
            problem = $"{LogFile.Name} is missing.";
        }

        if (log != TailResult.Whole || problem.Length > 0)
        {
            look.LogCheck = new(log, problem);
        }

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

        JudgeVersion(look);
        JudgeEvents(look);
        MeasureCoverage(look, elapsed);
        JudgeRefusals(look);
        lookedWall = now;
        lookedAt = time.GetTimestamp();
        foreach (int key in AlarmRules.Applicable(book))
        {
            Judge(key, look);
        }

        return look;
    }

    private void MeasureCoverage(Look look, TimeSpan elapsed)
    {
        bool whole = look.VerifiedLog && look.Replies != ReplyCheck.Missing && facts.Ahead != true
            && book.Latest.GetValueOrDefault(Events.LogNotWritten.Number) is not { Open: true };
        bool atLook = facts.LatestEntry is { } entry && entry <= look.Now && look.Now - entry < TimeSpan.FromSeconds(1);
        if (whole && logVerified && !facts.Interrupted && (elapsed <= Often + Settle || logAtLastLook && atLook))
        {
            look.Covered = elapsed;
        }

        logVerified = whole;
        logAtLastLook = atLook;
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
            else if (key == Alarm.Clock && (found.At - old.Last >= Idle || found.Mark.Length > 0 && found.Mark != old.Mark))
            {
                Change(old with { Last = found.At, Mark = found.Mark.Length > 0 ? found.Mark : old.Mark }, Events.AlarmCounted, tell: false);
            }
        }
        else if (old is { Open: true } && !book.Fresh.Contains(key))
        {
            if (rule.RepeatWindow is { } window && look.Covered > TimeSpan.Zero)
            {
                old = old with { Covered = old.Covered + (look.Covered > window ? window : look.Covered) };
                book.Keep(old);
            }

            if (rule.IsOver(look, old))
            {
                string note = key switch
                {
                    Alarm.Clock => "observed",
                    Alarm.File => old.Note.Length > 0 ? "read" : "saved",
                    Alarm.Version => old.Note + look.VersionRecovery,
                    Alarm.Dotnet => old.Note + "|" + look.SafeDotnet?.Note,
                    Alarm.Hung when look.Ended => "stopped",
                    Alarm.Hung or Alarm.Down => "activity",
                    _ when key == Events.LogNotWritten.Number => "written",
                    _ => rule.RepeatWindow is null ? old.Note : "group",
                };
                Change(old with { Ended = Max(old.Last, look.Now), Note = note }, Events.AlarmEnded, tell);
            }
        }
    }

    private void Load(CancellationToken cancellationToken)
    {
        AlarmBook saved = new();
        bool bad = saved.Read(folder, time, cancellationToken, book.HistoryMark, fileBad && !knownEmpty) is TailResult.Broken or TailResult.Moving;
        if (!loaded)
        {
            checkpoint = saved.Checkpoint;
            gap = savedGap = saved.Gap;
        }

        book.Remember(saved);
        if (!loaded || !bad)
        {
            foreach (Alarm alarm in saved.Latest.Values.Where(one => !book.Latest.ContainsKey(one.Key)))
            {
                book.Keep(alarm);
            }

            if (!loaded || fileBad)
            {
                startup = bad || book.Incomplete ? NotLoaded : OpenAlarms();
            }
        }

        loaded = true;
        fileBad = bad;
    }

    private void StartAnew(DateTimeOffset now)
    {
        facts.StartAnew(now);
        book.PullBack(now);
        waitingForReplies = null;
        ownVisits = null;
        newestRun = liveStop = seenStop = null;
        started = signAt = time.GetTimestamp();
        lifeAt = lifeAt is null ? null : started;
        lifeSeen = ComputerClock.NotAfter(lifeSeen, now);
        wokeAt = lookedAt is null ? null : started;
        signAtWake = sign;
        jumpedAt = now;
    }

    private void JudgeClock(LiveState? state, bool setBack, TimeSpan elapsed, Look look)
    {
        Alarm? old = book.Latest.GetValueOrDefault(Alarm.Clock);
        bool lineAhead = facts.Ahead == true && old?.Mark != facts.AheadMark;
        if (setBack || lineAhead || state is not null && ComputerClock.IsAhead(state.Time, look.Now))
        {
            look.ClockBack = new(look.Now, Mark: lineAhead ? facts.AheadMark : "");
        }

        bool report = signNew && state is { Stopped: false } && state.Started == newestRun && state.Started <= state.Time
            && state.Time > lookedWall && state.Time <= look.Now && look.Now - state.Time <= Settle;
        bool log = look.VerifiedLog && !facts.Interrupted;
        if (old is not { Open: true } || look.ClockBack is not null || facts.Ahead == true || !(report || log)
            || elapsed <= TimeSpan.Zero || elapsed > Often + Settle || look.Now - lookedWall > Often + Settle)
        {
            clockObserved = TimeSpan.Zero;
            return;
        }

        clockObserved += elapsed;
        look.ClockObserved = clockObserved;
        look.TimesFit = report || log && facts.Ahead == false && facts.LatestEntry > lookedWall && facts.LatestEntry <= look.Now;
    }

    private bool JudgeLive(LiveState? state, Look look, RuntimeCheck? assessment)
    {
        DateTimeOffset now = look.Now;
        bool bad = live.Problem.Length > 0;
        look.LiveTrouble = bad ? new(now) : null;
        look.LiveRead = state is not null;
        Alarm? availability = book.Latest.GetValueOrDefault(Alarm.Down);
        DateTimeOffset? lastStop = availability is { Open: true, Note: "stopped" or "crash" } ? availability.Last : null;
        bool currentRun = state is not null && !(state.Started < newestRun) && !(state.Started < lastStop);
        if (currentRun && state is not null && state.Started <= state.Time && state.Time <= now && now - state.Time <= Settle)
        {
            newestRun = state.Started;
        }

        bool advancing = currentRun && state is { Stopped: false } && state.Started <= state.Time
            && lookedAt.HasValue && state.Time > lookedWall && (sign is null || state.Time > sign)
            && state.Time <= now && now - state.Time <= Settle;
        if (state is not null && state.Time != sign)
        {
            bool near = (now - state.Time).Duration() <= Settle;
            signNew = signSeen = lookedAt is not null && (near || state.Time > sign);
            sign = state.Time;
            signAt = time.GetTimestamp();
        }

        DateTimeOffset seen = state is null ? now : ComputerClock.NotAfter(state.Time, now);
        if (currentRun && state is { Stopped: true } && state.Time <= now && !(facts.Started > seen))
        {
            liveStop ??= seen;
        }
        else if (advancing || facts.Started > liveStop)
        {
            liveStop = null;
        }

        DateTimeOffset? stopped = look.VerifiedLog ? facts.Stopped : null;
        if (liveStop is { } recorded && !(stopped >= recorded))
        {
            stopped = recorded;
        }

        DateTimeOffset? crash = look.VerifiedLog ? facts.Crashed : null;
        bool running = state is { Stopped: false } && !(stopped >= seen) && !(crash >= seen);
        if (running && state is not null && state.Time <= now && now - state.Time <= Settle)
        {
            if (currentRun && !(facts.Started > state.Time))
            {
                assessment?.Apply(state, look);
            }

            ObserveVisits(state, look);
        }

        if (running && advancing && !(facts.Started > seen))
        {
            look.Activity = seen;
        }

        if (look.VerifiedLog && facts.Served is { } reply && reply >= lookedWall && now - reply <= Settle
            && !(liveStop >= reply) && !(look.Activity >= reply))
        {
            look.Activity = reply;
        }

        if (look.Activity is { } activity)
        {
            lifeAt = time.GetTimestamp();
            lifeSeen = activity;
            lifeOnlyInLog = !advancing;
        }

        DateTimeOffset? lastActivity = availability is { Open: false, Note: "activity" } ? availability.Ended : null;
        if (lifeAt.HasValue && !(lastActivity >= lifeSeen))
        {
            lastActivity = lifeSeen;
        }

        stopped = stopped < lastActivity ? null : stopped;
        crash = crash < lastActivity ? null : crash;

        if (stopped != seenStop)
        {
            seenStop = stopped;
            stopSeenAt = time.GetTimestamp();
        }

        if (wokeAt is { } wake && time.GetElapsedTime(wake) < Settle)
        {
            return false;
        }

        bool silent = time.GetElapsedTime(signAt) >= Settle;
        TimeSpan? sinceLife = lifeAt is { } last ? time.GetElapsedTime(last) : null;
        if (stopped is { } stop)
        {
            look.Ended = time.GetElapsedTime(stopSeenAt) >= StopGrace;
            look.Gone = look.Ended ? new(stop, "stopped") : null;
        }
        else if (crash is { } failed)
        {
            look.Ended = true;
            look.Gone = new(failed, "crash");
        }
        else if (running)
        {
            look.Silent = silent && !(sinceLife < Settle) ? new(seen) : null;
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

        look.Sick = state.Healthy || facts.ConfirmedVisit > seen ? null : new(seen);
        look.SwitchesRead = signNew && state.SwitchesRead == true;
        look.LogRoom = signNew && state.LogRoom == true && state.Time > lookedWall && state.Time <= now;
        if (look.LogRoom && now - state.Time <= Settle && facts.Started >= state.Started
            && facts.RecordedReply > facts.Started && facts.RecordedReply <= state.Time)
        {
            look.RecordedReply = facts.RecordedReply;
        }

        return true;
    }

    private void ObserveVisits(LiveState state, Look look)
    {
        if (state.Steps.FirstOrDefault(static step => step.Name == LiveStep.OwnVisit) is not { } visit || visit.Refused > visit.Times)
        {
            return;
        }

        long passed = visit.Times - visit.Refused;
        if (state.LastSuccessfulCheck is { } check)
        {
            ownVisits = null;
            if (state.Healthy && passed > 0 && state.Started <= check && check <= state.Time && !(facts.Started > check))
            {
                look.LastSuccessfulCheck = check;
            }

            return;
        }

        if (ownVisits is { } last && last.Run == state.Started)
        {
            if (state.Time <= last.At || passed < last.Passed || visit.Refused < last.Refused)
            {
                return;
            }

            look.SuccessfulVisitAfter = state.Healthy && passed > last.Passed ? last.At : null;
        }

        ownVisits = (state.Started, state.Time, passed, visit.Refused);
    }

    private ReplyCheck CheckReplies(LiveState? state, DateTimeOffset now, bool whole) =>
        whole && tail.Problem.Length == 0 && state is { Stopped: false }
            && state.Time <= now && now - state.Time <= Settle
            && !(facts.Stopped >= state.Time || facts.Crashed >= state.Time || facts.Started > state.Time)
            ? facts.CompareReplies(state) : ReplyCheck.Unknown;

    private void JudgeSilence(LiveState? state, Look look)
    {
        look.Replies = CheckReplies(state, look.Now, look.LogWhole);
        if (state is null || look.Replies != ReplyCheck.Missing)
        {
            waitingForReplies = null;
            return;
        }

        if (waitingForReplies is null || waitingForReplies.Started != state.Started
            || facts.CompareReplies(waitingForReplies) != ReplyCheck.Missing)
        {
            waitingForReplies = state;
            waitingSince = time.GetTimestamp();
        }
        else if (time.GetElapsedTime(waitingSince) >= AlarmFacts.QuietTime)
        {
            look.Unlogged = new(look.Now);
        }
    }

    private void JudgeRefusals(Look look)
    {
        DateTimeOffset now = look.Now;
        foreach ((int key, AlarmSurge.Episode episode) in facts.Past)
        {
            if (Alarm.Combined(key) && (!logVerified || facts.Interrupted))
            {
                continue;
            }

            if (!book.Latest.TryGetValue(key, out Alarm? existing) || existing.Last < episode.Since && !existing.Open)
            {
                Change(new Alarm(key, episode.Since, episode.Last, episode.Count, episode.Count, episode.Last, "")
                {
                    Trigger = episode.Count, Note = Alarm.OpeningCounts(key, episode.Count, episode.Secondary, past: true),
                }, Events.AlarmEnded);
            }
        }

        foreach ((int key, AlarmSurge surge) in facts.Surges)
        {
            Alarm? old = book.Latest.GetValueOrDefault(key);
            bool combined = Alarm.Combined(key);
            if (!look.LogWhole || combined && !look.VerifiedLog)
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
                        Trigger = pending.Count, Baseline = pending.Baseline, LowSince = combined ? null : surge.LowSince,
                        Note = Alarm.OpeningCounts(key, pending.Count, pending.Secondary),
                    });
                }
                else if (surge.Loud && (old is null || hit is not null))
                {
                    long count = Math.Min(Alarm.MaxCount, surge.Recent);
                    Update(old, new Alarm(key, now, now, count, 0, null, hit?.Mark ?? "")
                    {
                        Trigger = count, Baseline = surge.Before, Note = Alarm.OpeningCounts(key, count, surge.Secondary),
                    });
                }

                continue;
            }

            long trigger = old.Trigger > 0 ? old.Trigger : old.Told;
            bool calm = surge.Recent < AlarmSurge.Always && (surge.Recent * 2 < trigger
                || now - old.Since >= TimeSpan.FromHours(1) && !AlarmSurge.Opens(surge.Recent, (long)old.Baseline));
            bool continuous = !combined || now == lookedWall || look.Covered > TimeSpan.Zero && look.Covered <= Often + Settle;
            DateTimeOffset? low = !calm || combined && (!logVerified || facts.Interrupted) ? null
                : continuous && old.LowSince is { } since && since >= jumpedAt ? since : now;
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
        if (!look.VerifiedLog || facts.Current is not { } run)
        {
            return;
        }

        Alarm? old = book.Latest.GetValueOrDefault(Alarm.Version);
        long failures = facts.MoreFailures();
        if (old is not { Open: true })
        {
            if (failures > 0 && (old is null || !old.Note.StartsWith(run.Id, StringComparison.Ordinal)
                || failures > old.Count && run.RecentWorse(old.Baseline)))
            {
                Update(old, new Alarm(Alarm.Version, look.Now, look.Now, Math.Min(failures, Alarm.MaxCount), 0, null, "")
                {
                    Note = run.Id, Baseline = facts.Baseline,
                });
            }

            return;
        }

        bool same = old.Note == run.Id;
        if (run.Improved(same, old.Baseline))
        {
            look.VersionRecovery = same ? "/same" : "/replacement";
        }
        else if (same && failures > old.Count)
        {
            Update(old, old with { Count = Math.Min(failures, Alarm.MaxCount), Last = Max(old.Last, look.Now) });
        }
    }

    private void JudgeEvents(Look look)
    {
        foreach ((int key, AlarmFacts.Hit? hit, DateTimeOffset at, string mark, long lost) in facts.Ends)
        {
            if (hit is not null)
            {
                CountEvent(key, hit);
            }

            if (book.Latest.GetValueOrDefault(key) is not { Open: true } old)
            {
                continue;
            }

            bool accepted = AlarmRules.Of(key).AcceptEndLine(look);
            if (Alarm.Certificate(key) && (!accepted || at > look.Now))
            {
                Change(old with { Mark = mark }, Events.AlarmCounted, tell: false);
            }
            else if (accepted)
            {
                string note = key == Events.LogNotWritten.Number ? lost.ToString(CultureInfo.InvariantCulture) : old.Note;
                Change(old with { Ended = Max(old.Last, at), Mark = mark, Note = note }, Events.AlarmEnded);
            }
        }

        foreach ((int key, AlarmFacts.Hit hit) in facts.Hits)
        {
            CountEvent(key, hit);
        }
    }

    private void CountEvent(int key, AlarmFacts.Hit hit)
    {
        Alarm? old = book.Latest.GetValueOrDefault(key);
        Alarm next = old is { Open: true }
            ? old with { Last = Max(old.Last, hit.Last), Count = Alarm.Add(old.Count, hit.Count), Mark = hit.Mark, Covered = TimeSpan.Zero }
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
        book.Stage(alarm, kind);
        if (tell)
        {
            string prefix = kind == Events.AlarmWorse ? "The problem became worse. " : "";
            notices.Add(prefix + alarm.Text(time.LocalTimeZone));
        }
    }

    private bool Save(CancellationToken cancellationToken)
    {
        file ??= new FileEventLog(Alarms, version, time, null, static _ => { }, AlarmBook.Name);
        return file.CheckNow() && book.Save(file, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), cancellationToken);
    }

    private (Guid Id, CloseReply Reply)[] CloseAsked(Look look, CancellationToken cancellationToken) =>
        [.. AlarmClosing.TakeAll(Alarms).Select(request => (request.Id, Close(request, look, cancellationToken)))];

    private CloseReply Close(CloseRequest request, Look look, CancellationToken cancellationToken)
    {
        AlarmRule rule = AlarmRules.Of(request.Key);
        Alarm? old = book.Latest.GetValueOrDefault(request.Key);
        if (request.Key == Alarm.Damaged && old is { Open: true } && !fileBad)
        {
            look.LogCheck ??= AlarmTail.VerifyForClose(folder, time, cancellationToken);
        }

        string refused = fileBad || book.Incomplete ? "The saved alarms cannot be read. Run agniwatch alarms."
            : rule.ClosedAs.Length == 0 ? "This alarm cannot be closed by hand. It ends when the records show that the problem is over."
            : old is not { Open: true } ? "No such alarm is open."
            : rule.StillSeen(look);
        if (refused.Length > 0 || old is null)
        {
            return new(false, "Nothing was closed. " + refused);
        }

        if (request.Key == Alarm.Quiet)
        {
            waitingForReplies = null;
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
        Look look = new(now);
        if (request.Key == Alarm.Quiet)
        {
            TailResult log = tail.Read((line, isNew) => facts.Take(line, isNew, now, now, book.Latest), cancellationToken);
            look.Replies = CheckReplies(live.ReadState(), now, log == TailResult.Whole);
        }

        CloseReply reply = Close(request, look, cancellationToken);
        return !reply.Done || Save(cancellationToken) ? reply : new(false, "Nothing was closed. The watcher's file, alarms/alarms.log, could not be written.");
    }

    private string Alarms { get; }

    private string CheckpointPath { get; }

    private void SaveCheckpoint(DateTimeOffset now)
    {
        try
        {
            string text = string.Create(CultureInfo.InvariantCulture, $"{now.UtcTicks}{Environment.NewLine}{gap}{Environment.NewLine}{book.Coverage()}");
            AlarmBook.WritePrivate(CheckpointPath, System.Text.Encoding.UTF8.GetBytes(text), replace: true);
            checkpoint = now;
            savedGap = gap;
            savedMark = book.HistoryMark;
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
        bool damaged = book.Incomplete || result is TailResult.Broken or TailResult.Moving || result == TailResult.Missing && book.Latest.Count > 0;
        return ([.. book.Newest().Select(one => one.Text(zone))], damaged);
    }

    private sealed class NoScreen : IAlarmWay
    {
        public ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken) => ValueTask.FromResult(true);
    }
}
