using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace Agni.Web;

public sealed class WebLog : IWebLog, IAsyncDisposable
{
    public const int MaxValueLength = 256;
    public const int MaxReasonLength = 4000;

    private const string LossReportKind = "lostLogs";

    private static readonly TimeSpan SecurityPeriod = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly SecurityEventKind[] SecurityKinds = Enum.GetValues<SecurityEventKind>();

    private readonly object gate = new();
    private readonly Stream output;
    private readonly WebRoutes routes;
    private readonly TimeSpan shutdownLimit;
    private readonly TimeProvider time;
    private readonly LogRoom commonRoom;
    private readonly LogRoom programRoom;
    private readonly LogRoom changedKeysRoom;
    private readonly LogRoom endedSessionsRoom;
    private readonly LogRoom[] rooms;
    private readonly long[] lostSecurity = new long[SecurityKinds.Length];
    private readonly long[] reportedSecurity = new long[SecurityKinds.Length];
    private readonly long[] pendingSecurity = new long[SecurityKinds.Length];
    private readonly Channel<byte> wake = Channel.CreateBounded<byte>(1);
    private readonly CancellationTokenSource abort = new();
    private readonly TaskCompletionSource stopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ITimer timer;
    private readonly Task<bool> writer;

    private LogEntry? inFlight;
    private Task<bool>? shutdown;
    private bool stopping;
    private bool failed;
    private bool finalLossReportTaken;
    private long lostLines;
    private long reportedLines;
    private long pendingLines;
    private long? lastLossReport;

    public WebLog(Stream output, WebRoutes routes, TimeProvider? timeProvider = null,
        int capacity = 1024, int securityCapacity = 1024, TimeSpan? shutdownLimit = null,
        int rareSecurityCapacity = 256)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(securityCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rareSecurityCapacity);
        var limit = shutdownLimit ?? TimeSpan.FromSeconds(5);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, TimeSpan.FromMilliseconds(uint.MaxValue - 1));

        this.output = output;
        this.routes = routes;
        commonRoom = new LogRoom(capacity, securityCapacity);
        changedKeysRoom = new LogRoom(rareSecurityCapacity, rareSecurityCapacity);
        endedSessionsRoom = new LogRoom(rareSecurityCapacity, rareSecurityCapacity);
        programRoom = new LogRoom(capacity, 0);
        rooms = [changedKeysRoom, endedSessionsRoom, commonRoom, programRoom];
        this.shutdownLimit = limit;
        time = timeProvider ?? TimeProvider.System;
        timer = time.CreateTimer(_ => ExpireWindows(), null, CheckInterval, CheckInterval);
        writer = Task.Run(WriteLoopAsync);
    }

    public long LostLines => Interlocked.Read(ref lostLines);

    public long LostSecurityEvents(SecurityEventKind kind) =>
        Interlocked.Read(ref lostSecurity[KindIndex(kind)]);

    public void Request(string? matchedRoutePattern, string method, int status, TimeSpan duration,
        string requestNumber, string? userNumber = null)
    {
        string route = Limit(routes.Resolve(matchedRoutePattern));
        string safeMethod = Limit(method);
        string number = Limit(requestNumber);
        string? user = userNumber is null ? null : Limit(userNumber);
        var entry = new LogEntry(time.GetUtcNow(), "request", json =>
        {
            json.WriteString("route", route);
            json.WriteString("method", safeMethod);
            json.WriteNumber("status", status);
            json.WriteNumber("durationMs", duration.TotalMilliseconds);
            json.WriteString("requestNumber", number);
            if (user is not null)
            {
                json.WriteString("userNumber", user);
            }
        });

        lock (gate)
        {
            Offer(entry);
        }
    }

    public void Program(Agni.Runtime.ProgramLogLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var entry = new LogEntry(time.GetUtcNow(), Agni.Runtime.ProgramLogLine.Kind, line.WriteFields);
        lock (gate)
        {
            Offer(entry);
        }
    }

    public void UnexpectedFailure(string errorNumber, string diagnosticReason)
    {
        string number = Limit(errorNumber);
        string reason = Limit(diagnosticReason, MaxReasonLength);
        var entry = new LogEntry(time.GetUtcNow(), "unexpectedFailure", json =>
        {
            json.WriteString("number", number);
            json.WriteString("reason", reason);
        });

        lock (gate)
        {
            Offer(entry);
        }
    }

    public void Security(SecurityEventKind kind, string? matchedRoutePattern, string visitorNumber)
    {
        int index = KindIndex(kind);
        string route = routes.Resolve(matchedRoutePattern);
        bool hasDigest = visitorNumber.Length > MaxValueLength;
        string visitorKey = hasDigest
            ? Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(visitorNumber.AsSpan())))
            : visitorNumber;
        var key = new SecurityEventKey(kind, route, visitorKey, hasDigest);
        LogRoom room = RoomFor(kind);

        lock (gate)
        {
            if (!stopping)
            {
                long now = time.GetTimestamp();
                if (room.Windows.TryGetValue(key, out SecurityWindow? window))
                {
                    if (time.GetElapsedTime(window.Started, now) < SecurityPeriod)
                    {
                        if (window.Repeats++ == 0)
                        {
                            window.FirstRepeat = time.GetUtcNow();
                        }

                        return;
                    }

                    room.Windows.Remove(key);
                    if (window.Repeats != 0)
                    {
                        Offer(RepeatsLine(key, window));
                    }
                }

                if (room.HasWindowRoom)
                {
                    window = new SecurityWindow(now, Limit(visitorNumber));
                    room.Windows.Add(key, window);
                    Offer(SecurityLine(key, window.Visitor, time.GetUtcNow(), 1));
                    return;
                }
            }

            Interlocked.Increment(ref lostSecurity[index]);
            Interlocked.Increment(ref lostLines);
            Signal();
        }
    }

    internal async Task DrainAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (gate)
            {
                if (failed || (inFlight is null && rooms.All(static room => room.Lines.Count == 0)))
                {
                    return;
                }
            }

            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        Task<bool> completion;
        lock (gate)
        {
            if (!stopping)
            {
                CloseWindows();
                stopping = true;
                stopRequested.SetResult();
                Signal();
            }

            shutdown ??= FinishAsync();
            completion = shutdown;
        }

        return completion.WaitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private async Task<bool> FinishAsync()
    {
        timer.Dispose();
        try
        {
            return await writer.WaitAsync(shutdownLimit, time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (gate)
            {
                Fail();
            }

            _ = abort.CancelAsync();
            return false;
        }
    }

    private void CloseWindows()
    {
        foreach (LogRoom room in rooms)
        {
            foreach ((SecurityEventKey key, SecurityWindow window) in room.Windows)
            {
                if (window.Repeats != 0)
                {
                    room.Lines.Enqueue(RepeatsLine(key, window));
                }
            }

            room.Windows.Clear();
        }
    }

    private void ExpireWindows()
    {
        lock (gate)
        {
            if (stopping)
            {
                return;
            }

            long now = time.GetTimestamp();
            foreach (LogRoom room in rooms)
            {
                foreach ((SecurityEventKey key, SecurityWindow window) in room.Windows)
                {
                    if (time.GetElapsedTime(window.Started, now) < SecurityPeriod
                        || (window.Repeats != 0 && !room.HasRoomForEndedWindow))
                    {
                        continue;
                    }

                    room.Windows.Remove(key);
                    if (window.Repeats != 0)
                    {
                        Offer(RepeatsLine(key, window));
                    }
                }
            }

            if (lostLines != reportedLines)
            {
                Signal();
            }
        }
    }

    private void Offer(LogEntry entry)
    {
        LogRoom room = entry.Kind == Agni.Runtime.ProgramLogLine.Kind ? programRoom : RoomFor(entry.SecurityKind);
        if (!stopping && room.HasLineRoom)
        {
            room.Lines.Enqueue(entry);
        }
        else
        {
            CountLost(entry);
        }

        Signal();
    }

    private void Signal() => wake.Writer.TryWrite(0);

    private async Task<bool> WriteLoopAsync()
    {
        bool afterFailure = false;
        try
        {
            while (true)
            {
                LogEntry? next;
                lock (gate)
                {
                    if (failed)
                    {
                        return false;
                    }

                    next = TakeNext();
                    inFlight = next;
                    if (next is null && stopping)
                    {
                        return true;
                    }
                }

                if (next is null)
                {
                    await wake.Reader.ReadAsync(abort.Token).ConfigureAwait(false);
                    continue;
                }

                if (await TryWriteLineAsync(next, afterFailure).ConfigureAwait(false))
                {
                    afterFailure = false;
                    continue;
                }

                afterFailure = true;
                await Task.WhenAny(stopRequested.Task, Task.Delay(CheckInterval, time, abort.Token)).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            lock (gate)
            {
                Fail();
            }

            return false;
        }
    }

    private async Task<bool> TryWriteLineAsync(LogEntry entry, bool afterFailure)
    {
        try
        {
            await WriteLineAsync(entry, afterFailure, abort.Token).ConfigureAwait(false);
            lock (gate)
            {
                inFlight = null;
                if (entry.Kind == LossReportKind && !failed)
                {
                    reportedLines = pendingLines;
                    pendingSecurity.CopyTo(reportedSecurity, 0);
                    lastLossReport = time.GetTimestamp();
                }
            }

            return true;
        }
        catch (Exception)
        {
            lock (gate)
            {
                if (stopping)
                {
                    Fail();
                }
                else
                {
                    CountLost(entry);
                    inFlight = null;
                }
            }

            return false;
        }
    }

    private LogEntry? TakeNext()
    {
        bool unreported = lostLines != reportedLines;
        if (!stopping && unreported
            && (lastLossReport is not long last || time.GetElapsedTime(last) >= CheckInterval))
        {
            return LossReport();
        }

        foreach (LogRoom room in rooms)
        {
            if (room.Lines.TryDequeue(out LogEntry? entry))
            {
                return entry;
            }
        }

        if (!stopping || !unreported || finalLossReportTaken)
        {
            return null;
        }

        finalLossReportTaken = true;
        return LossReport();
    }

    private LogEntry LossReport()
    {
        pendingLines = lostLines;
        long lines = pendingLines - reportedLines;
        var events = new long[SecurityKinds.Length];
        for (int index = 0; index < events.Length; index++)
        {
            pendingSecurity[index] = lostSecurity[index];
            events[index] = pendingSecurity[index] - reportedSecurity[index];
        }

        return new LogEntry(time.GetUtcNow(), LossReportKind, json =>
        {
            json.WriteNumber("lines", lines);
            json.WriteStartObject("securityEvents");
            foreach (SecurityEventKind kind in SecurityKinds)
            {
                long count = events[(int)kind];
                if (count != 0)
                {
                    json.WriteNumber(KindName(kind), count);
                }
            }

            json.WriteEndObject();
        });
    }

    private void Fail()
    {
        failed = true;
        if (!stopping)
        {
            CloseWindows();
            stopping = true;
        }

        if (inFlight is not null)
        {
            CountLost(inFlight);
            inFlight = null;
        }

        foreach (LogRoom room in rooms)
        {
            while (room.Lines.TryDequeue(out LogEntry? entry))
            {
                CountLost(entry);
            }
        }

        Signal();
    }

    private void CountLost(LogEntry entry)
    {
        if (entry.Kind == LossReportKind)
        {
            return;
        }

        if (entry.SecurityKind is SecurityEventKind kind)
        {
            Interlocked.Add(ref lostSecurity[(int)kind], entry.EventCount);
        }

        Interlocked.Increment(ref lostLines);
    }

    private async Task WriteLineAsync(LogEntry entry, bool afterFailure, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var buffer = new ArrayBufferWriter<byte>();
        if (afterFailure)
        {
            buffer.Write("\n"u8);
        }

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("time", entry.Time.UtcDateTime);
            json.WriteString("kind", entry.Kind);
            entry.WriteFields(json);
            json.WriteEndObject();
        }

        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
        await output.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private LogRoom RoomFor(SecurityEventKind? kind) => kind switch
    {
        SecurityEventKind.KeyOrPasswordChanged => changedKeysRoom,
        SecurityEventKind.SessionsEnded => endedSessionsRoom,
        _ => commonRoom,
    };

    private static LogEntry RepeatsLine(SecurityEventKey key, SecurityWindow window) =>
        SecurityLine(key, window.Visitor, window.FirstRepeat, window.Repeats);

    private static LogEntry SecurityLine(SecurityEventKey key, string visitor, DateTimeOffset when, long count)
    {
        string route = Limit(key.Route);
        return new LogEntry(when, KindName(key.Kind), json =>
        {
            json.WriteString("route", route);
            json.WriteString("visitorNumber", visitor);
            json.WriteNumber("count", count);
        }, key.Kind, count);
    }

    private static string Limit(string value, int maximum = MaxValueLength)
    {
        if (value.Length <= maximum)
        {
            return value;
        }

        int length = char.IsHighSurrogate(value[maximum - 1]) ? maximum - 1 : maximum;
        return value[..length];
    }

    private static int KindIndex(SecurityEventKind kind)
    {
        int index = (int)kind;
        ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(kind));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, SecurityKinds.Length, nameof(kind));
        return index;
    }

    private static string KindName(SecurityEventKind kind) => kind switch
    {
        SecurityEventKind.RefusedAccess => "refusedAccess",
        SecurityEventKind.FailedLogin => "failedLogin",
        SecurityEventKind.CrossSiteRefusal => "crossSiteRefusal",
        SecurityEventKind.LimitReached => "limitReached",
        SecurityEventKind.BrokenRequest => "brokenRequest",
        SecurityEventKind.KeyOrPasswordChanged => "keyOrPasswordChanged",
        SecurityEventKind.SessionsEnded => "sessionsEnded",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
