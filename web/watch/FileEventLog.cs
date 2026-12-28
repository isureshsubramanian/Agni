using System.Buffers;
using System.Threading.Channels;

namespace AgniWatch;

public sealed class FileEventLog : IEventLog
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);
    private readonly Lock gate = new();
    private readonly string folder;
    private readonly string version;
    private readonly Channel<Entry> queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(1024) { SingleReader = true });
    private readonly ArrayBufferWriter<byte> line = new();
    private readonly Repeats repeats;
    private readonly ITimer timer;
    private readonly TimeProvider time;
    private readonly Task writer;
    private Task? finish;
    private LogFile? file;
    private long number;
    private byte[] chain = new byte[32];
    private long lost;
    private long failedAt;
    private volatile bool canWrite;

    public FileEventLog(string folder, string version) : this(folder, version, TimeProvider.System)
    {
    }

    internal FileEventLog(string folder, string version, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(folder);
        this.folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        this.version = LogText.Clean(version);
        this.time = time;
        repeats = new(time, Append);
        TryOpen();
        writer = Task.Run(DrainAsync);
        timer = time.CreateTimer(Tick, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    public bool CanWrite => canWrite;

    public string Problem { get; private set; } = "";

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
        if (happening.Kind.Number == Events.LogInterrupted.Number || happening.Kind.Number == Events.LogResumed.Number)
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
            if (lost > 0)
            {
                Console.Error.WriteLine(FormattableString.Invariant($"Security log stopped with {lost} event(s) unwritten."));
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
        if (file is not null)
        {
            try
            {
                WriteLine(happening, times);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Failed(error);
            }
        }

        lost += times ?? 1;
    }

    private void RetryOpen()
    {
        if (file is null && time.GetElapsedTime(failedAt) >= Retry)
        {
            TryOpen();
        }
    }

    private void TryOpen()
    {
        try
        {
            file = LogFile.Open(folder);
            LogChain.ScanResult found = LogChain.Scan(file.Stream);
            if (found.Refuse || found.Number < number
                || (found.Number == number && !found.Chain.AsSpan().SequenceEqual(chain)))
            {
                throw new LogProblemException("The security log is damaged or was changed. Keep the file as evidence: move it to another place, then start again.");
            }

            file.CheckPlace();
            number = found.Number;
            chain = found.Chain;
            if (found.DamageDetail is { } damage)
            {
                if (found.NeedsEnd)
                {
                    file.CheckPlace();
                    file.Stream.Write(LogChain.EndInterrupted);
                }

                WriteLine(OwnEvent(Events.LogInterrupted, damage), null);
            }

            if (failedAt != 0)
            {
                WriteLine(OwnEvent(Events.LogResumed, "events lost while the log could not be written"), lost);
                lost = 0;
            }

            failedAt = 0;
            canWrite = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Failed(error);
        }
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
            Console.Error.WriteLine($"Alarm WEB-0901. The security log cannot be written. {Problem}");
        }

        failedAt = time.GetTimestamp();
    }

    private LogLine OwnEvent(EventKind kind, string detail) =>
        new(time.GetUtcNow(), kind, "", "", "", "", 0, 0, detail);

    private sealed record Entry(string Who, string From, string Address, string Detail, LogLine Line);
}
