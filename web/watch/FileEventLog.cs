using System.Buffers;
using System.Globalization;
using System.Threading.Channels;

namespace AgniWatch;

public sealed class FileEventLog : IEventLog
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);
    private readonly Lock gate = new();
    private readonly string folder;
    private readonly string name;
    private readonly string version;
    private readonly Channel<Entry> queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(1024) { SingleReader = true });
    private readonly ArrayBufferWriter<byte> line = new();
    private readonly Repeats repeats;
    private readonly ITimer timer;
    private readonly TimeProvider time;
    private readonly LogLimits limits;
    private readonly Task writer;
    private readonly Action<string> tell;
    private Task? finish;
    private LogFile? file;
    private long number;
    private byte[] chain = new byte[32];
    private long lost;
    private long failedAt;
    private DateOnly day;
    private long stored;
    private readonly List<LogLine> notes = [];
    private readonly HashSet<string> stuck = new(StringComparer.Ordinal);
    private bool changing;
    private volatile bool canWrite;

    public FileEventLog(string folder, string version, LogLimits? limits = null) : this(folder, version, TimeProvider.System, limits)
    {
    }

    internal FileEventLog(string folder, string version, TimeProvider time, LogLimits? limits = null, Action<string>? tell = null, string name = LogFile.Name)
    {
        this.name = name;
        this.tell = tell ?? Console.Error.WriteLine;
        ArgumentNullException.ThrowIfNull(folder);
        this.folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        this.version = LogText.Clean(version);
        this.time = time;
        this.limits = limits ?? LogLimits.Usual;
        repeats = new(time, Append);
        TryOpen();
        writer = Task.Run(DrainAsync);
        timer = time.CreateTimer(Tick, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    public bool CanWrite => canWrite;

    public LastRun? LastRun { get; private set; }

    internal bool AllWritten => lost == 0;

    public string Problem { get; private set; } = "";

    public bool HasRoom
    {
        get
        {
            lock (gate)
            {
                return file is not null && !IsNearlyFull(file);
            }
        }
    }

    public bool CheckNow()
    {
        lock (gate)
        {
            RetryOpen();
            if (file is null)
            {
                return false;
            }

            try
            {
                file.CheckPlace();
                KeepUp(file);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Failed(error);
                return false;
            }
        }
    }

    public void Write(Happening happening)
    {
        ArgumentNullException.ThrowIfNull(happening);
        ArgumentNullException.ThrowIfNull(happening.Kind);
        if (happening.Kind.Number >= Events.LogInterrupted.Number && happening.Kind.Number <= Events.LogFileMissing.Number)
        {
            throw new ArgumentException("This event is reserved for the security log.", nameof(happening));
        }

        LogLine clean = LogLine.FromEvent(happening, time.GetUtcNow());
        if (happening.Kind.Weight == Weight.Alarm)
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(finish is not null, this);
                Append(clean, null);
            }

            return;
        }

        Entry entry = new(Repeats.Match(happening.Who, clean.Who), Repeats.Match(happening.From, clean.From),
            Repeats.Match(happening.Address, clean.Address), Repeats.Match(happening.Detail, clean.Detail), clean);
        if (queue.Writer.TryWrite(entry))
        {
            return;
        }

        try
        {
            queue.Writer.WriteAsync(entry).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException)
        {
            throw new ObjectDisposedException(nameof(FileEventLog));
        }
    }

    internal async Task<bool> RecordApprovalAsync(Happening happening, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (happening.Kind != Events.ChangeApproved || !canWrite)
        {
            return false;
        }

        TaskCompletionSource<bool> written = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Entry entry = new("", "", "", "", LogLine.FromEvent(happening, time.GetUtcNow()), written);
        return queue.Writer.TryWrite(entry) && await written.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal string? WriteAlarm(Happening happening)
    {
        lock (gate)
        {
            RetryOpen();
            if (!canWrite)
            {
                return null;
            }

            Write(happening);
            return canWrite ? Convert.ToHexString(chain) : null;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            queue.Writer.TryComplete();
            return new ValueTask(finish ??= FinishAsync());
        }
    }

    private async Task DrainAsync()
    {
        await foreach (Entry entry in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (gate)
            {
                if (entry.Confirmation is { } completed)
                {
                    bool saved = false;
                    try
                    {
                        saved = file is not null && canWrite && Try(log =>
                        {
                            log.KeepUp(log.file!);
                            log.WriteLine(entry.Line, null);
                            log.file!.Stream.Flush(flushToDisk: true);
                        });
                    }
                    finally
                    {
                        completed.TrySetResult(saved);
                    }

                    continue;
                }

                if (!canWrite)
                {
                    Append(entry.Line, null);
                    continue;
                }

                repeats.Write(entry.Who, entry.From, entry.Address, entry.Detail, entry.Line, time.GetTimestamp());
            }
        }
    }

    private async Task FinishAsync()
    {
        await timer.DisposeAsync().ConfigureAwait(false);
        await writer.ConfigureAwait(false);
        lock (gate)
        {
            repeats.Finish();
            if (lost > 0 && file is null)
            {
                TryOpen(last: true);
            }

            if (lost > 0)
            {
                tell(FormattableString.Invariant($"Security log stopped with {lost} event(s) unwritten."));
            }

            file?.Dispose();
        }
    }

    private void Tick(object? state)
    {
        if (!gate.TryEnter())
        {
            return;
        }

        try
        {
            RetryOpen();
            if (file is not null && Today > day)
            {
                Try(static log => log.KeepUp(log.file!));
            }

            repeats.Flush(time.GetTimestamp());
        }
        finally
        {
            gate.Exit();
        }
    }

    private void Append(LogLine happening, long? times)
    {
        RetryOpen();
        if (file is null || !Try(log =>
        {
            log.KeepUp(log.file!);
            log.WriteLine(happening, times);
        }))
        {
            lost += times ?? 1;
        }
    }

    private bool Try(Action<FileEventLog> work)
    {
        try
        {
            work(this);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Failed(error);
            return false;
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private void KeepUp(LogFile current)
    {
        if (current.Stream.Position > 0 && (Today > day || current.Stream.Position >= limits.PartBytes))
        {
            int part = LogArchive.List(folder).Where(one => one.Day == day).Select(static one => one.Part).DefaultIfEmpty().Max() + 1;
            string name = LogArchive.NameOf(day, part);
            string link = LogArchive.Link(name, chain);
            current.Retire(name);
            changing = true;
            number = 0;
            chain = new byte[32];
            DeleteOld();
            current.Reopen();
            day = Today > day ? Today : day;
            WriteLine(OwnEvent(Events.LogContinues, link), null);
            changing = false;
            WriteNotes();
            WarnNearlyFull();
        }
        else if (current.Stream.Position == 0 && Today > day)
        {
            day = Today;
        }

        CheckRoom(current);
    }

    private void CheckRoom(LogFile current)
    {
        if (stored + current.Stream.Length >= limits.Bytes)
        {
            throw new LogProblemException(string.Create(CultureInfo.InvariantCulture,
                $"The security log has used up its space of {limits.Bytes / (1024 * 1024)} MB. Give it more with log_megabytes in web.settings, or move the oldest security log files to another place."));
        }
    }

    private void DeleteOld()
    {
        List<string> deleted = [], kept = [];
        stored = 0;
        foreach (LogArchive old in LogArchive.List(folder))
        {
            if (IsOver(old))
            {
                try
                {
                    File.Delete(Path.Combine(folder, old.Name));
                    deleted.Add(old.Name);
                    continue;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (stuck.Add(old.Name))
                    {
                        kept.Add(old.Name);
                    }
                }
            }

            stored += old.Length;
        }

        if (deleted.Count > 0)
        {
            notes.Add(OwnEvent(Events.LogDeleted, Range(deleted)));
        }

        if (kept.Count > 0)
        {
            notes.Add(OwnEvent(Events.LogNotDeleted, Range(kept)));
        }
    }

    private bool IsOver(LogArchive old) => old.Day < Today.AddDays(-limits.Days);

    private static string Range(List<string> names) =>
        string.Create(CultureInfo.InvariantCulture, $"{names.Count} file(s), from {names[0]} to {names[^1]}");

    private void WriteNotes()
    {
        while (notes.Count > 0)
        {
            WriteLine(notes[0], null);
            notes.RemoveAt(0);
        }
    }

    private void WarnNearlyFull()
    {
        if (file is not null && IsNearlyFull(file))
        {
            WriteLine(OwnEvent(Events.LogNearlyFull, "more than 80 percent are used"), null);
            tell("Alarm WEB-0907. The security log has used more than 80 percent of its space. When it is full, changes and sign-ins stop. Give it more with log_megabytes in web.settings.");
        }
    }

    private bool IsNearlyFull(LogFile current) => stored + current.Stream.Length >= limits.Bytes / 10 * 8;

    private void RetryOpen()
    {
        if (file is null && time.GetElapsedTime(failedAt) >= Retry)
        {
            TryOpen();
        }
    }

    private void TryOpen(bool last = false)
    {
        try
        {
            file = LogFile.Open(folder, name);
            List<LogArchive> archives = LogArchive.List(folder);
            stored = archives.Sum(static one => one.Length);
            if (!last && !archives.Exists(one => IsOver(one) && !stuck.Contains(one.Name)))
            {
                CheckRoom(file);
            }

            LastRun run = new();
            LogChain.ScanResult found = LogChain.Scan(file.Stream, LastRun is null ? run.Take : null);
            if (found.Refuse || found.Number < number
                || (found.Number == number && !found.Chain.AsSpan().SequenceEqual(chain)))
            {
                throw new LogProblemException("The security log is damaged or was changed. Keep the file as evidence: move it to another place, then start again.");
            }

            file.CheckPlace();
            number = found.Number;
            chain = found.Chain;
            LogArchive? newest = archives.LastOrDefault(one => !IsOver(one));
            day = found.Day ?? Today;
            day = newest?.Day > day ? newest.Day : day;
            if (found.DamageDetail is { } damage)
            {
                if (found.NeedsEnd)
                {
                    file.CheckPlace();
                    file.Stream.Write(LogChain.EndInterrupted);
                }

                WriteLine(OwnEvent(Events.LogInterrupted, damage), null);
            }

            if (found.Number == 0 && newest is not null)
            {
                using FileStream old = LogFile.OpenRead(Path.Combine(folder, newest.Name));
                WriteLine(OwnEvent(Events.LogContinues, LogArchive.Link(newest.Name, LogChain.Scan(old).Chain)), null);
                if (!changing)
                {
                    WriteLine(OwnEvent(Events.LogFileMissing, "somebody removed it, or the website stopped just while it changed files"), null);
                }

                changing = false;
            }

            DeleteOld();
            WriteNotes();
            if (!last)
            {
                CheckRoom(file);
                WarnNearlyFull();
            }

            if (failedAt != 0)
            {
                WriteLine(OwnEvent(Events.LogResumed, "events lost while the log could not be written"), lost);
                lost = 0;
            }

            LastRun ??= run.IsKnown || newest is null ? run : Older(run, newest.Name);
            failedAt = 0;
            canWrite = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Failed(error);
        }
    }

    private LastRun Older(LastRun run, string name)
    {
        try
        {
            LastRun older = new();
            using FileStream file = LogFile.OpenRead(Path.Combine(folder, name));
            LogChain.Scan(file, older.Take);
            run.ContinueFrom(older);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return run;
        }

        return run;
    }

    private void WriteLine(LogLine happening, long? times)
    {
        LogFile destination = file ?? throw new InvalidOperationException("The security log is closed.");
        destination.CheckPlace();
        (byte[] bytes, byte[] next) = happening.Encode(line, version, number + 1, chain, times);
        destination.Stream.Write(bytes);
        number++;
        chain = next;
    }

    private void Failed(Exception error)
    {
        Problem = error is LogProblemException ? error.Message : "The system does not let the website write its security log. Check the disk space and the rights of the log folder.";
        canWrite = false;
        file?.Dispose();
        file = null;
        if (failedAt == 0)
        {
            tell($"Alarm WEB-0901. The security log cannot be written. {Problem}");
        }

        failedAt = time.GetTimestamp();
    }

    private LogLine OwnEvent(EventKind kind, string detail) =>
        new(time.GetUtcNow(), kind, "", "", "", "", 0, 0, detail);

    private sealed record Entry(string Who, string From, string Address, string Detail, LogLine Line, TaskCompletionSource<bool>? Confirmation = null);
}
