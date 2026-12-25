using System.Text;
using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Web.Tests.ErrorsLogs;

internal static class LogTests
{
    internal const string Hostile = "\0\r\n\t\u001b\u007f\u0085\u2028\u2029\"\\}{";

    private static readonly WebRoutes Routes = new(["/orders/{id}"]);
    private static readonly string[] RetainedRequestNumbers = ["first", "second", "third"];

    [Test]
    private static async Task HostileStringsAreEscapedAndBounded(CancellationToken cancellationToken)
    {
        string data = Hostile + new string('x', 5000);
        string limited = data[..WebLog.MaxValueLength];
        var clock = new TestClock();
        using var output = new MemoryStream();
        await using var log = new WebLog(output, new WebRoutes([data]), clock);
        log.Request(data, data, 400, TimeSpan.FromMilliseconds(1.5), data, data);
        log.UnexpectedFailure(data, data);
        log.Security(SecurityEventKind.BrokenRequest, data, data);
        log.Security(SecurityEventKind.BrokenRequest, data, data + "different");
        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        string raw = Encoding.UTF8.GetString(output.ToArray());
        Check.Equal(4, raw.Count(character => character == '\n'));
        Check.True(raw.All(character => character == '\n' || character is >= ' ' and <= '~'), "only printable ASCII and line terminators");

        JsonElement[] lines = Lines(output);
        foreach ((int index, string column) in new[]
        {
            (0, "route"), (0, "method"), (0, "requestNumber"), (0, "userNumber"),
            (1, "number"), (1, "reason"), (2, "route"), (2, "visitorNumber"), (3, "visitorNumber"),
        })
        {
            string expected = column == "reason" ? data[..4000] : limited;
            Check.Equal(expected, lines[index].GetProperty(column).GetString(), column);
        }

        Check.Equal(400, lines[0].GetProperty("status").GetInt32());
        Check.Equal(1.5, lines[0].GetProperty("durationMs").GetDouble());
        Check.Equal(DateTimeOffset.UnixEpoch, lines[0].GetProperty("time").GetDateTimeOffset());
        Check.Equal(1L, lines[2].GetProperty("count").GetInt64());
        Check.Equal(1L, lines[3].GetProperty("count").GetInt64());
    }

    [Test]
    private static async Task ConcurrentRequestsProduceWholeLines(CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await using var log = new WebLog(output, Routes);
        await Task.WhenAll(Enumerable.Range(0, 500).Select(index => Task.Run(() =>
        {
            log.Request(index == 0 ? "/orders/secret?token=secret" : "/orders/{id}", "GET",
                200, TimeSpan.Zero, "request-" + index);
            log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "visitor");
        }, cancellationToken))).ConfigureAwait(false);

        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = Lines(output);
        Check.Equal(502, lines.Length);
        Check.Equal(500, lines.Where(line => line.GetProperty("kind").GetString() == "request")
            .Select(line => line.GetProperty("requestNumber").GetString()).Distinct().Count());
        JsonElement unmatched = lines.Single(line => line.TryGetProperty("requestNumber", out JsonElement id)
            && id.GetString() == "request-0");
        Check.Equal(WebRoutes.Unmatched, unmatched.GetProperty("route").GetString());
        Check.True(!unmatched.TryGetProperty("userNumber", out _), "an unknown user is omitted");
        Check.Equal(499L, lines[^1].GetProperty("count").GetInt64());
        Check.Equal(0L, log.LostLines);
    }

    [Test]
    private static async Task SlowOutputDoesNotStopRequestsAndQueueLossIsReported(CancellationToken cancellationToken)
    {
        using var output = new GatedOutput();
        await using var log = new WebLog(output, Routes, capacity: 2);
        try
        {
            Request(log, "first");
            await output.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
            foreach (string number in new[] { "second", "third", "lost1", "lost2" })
            {
                Request(log, number);
            }

            Check.Equal(2L, log.LostLines);
        }
        finally
        {
            output.Release();
        }

        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = Lines(output);
        Check.SameItems(RetainedRequestNumbers, lines
            .Where(line => line.GetProperty("kind").GetString() == "request")
            .Select(line => line.GetProperty("requestNumber").GetString()));
        Check.Equal(2L, lines.Where(line => line.GetProperty("kind").GetString() == "lostLogs")
            .Sum(line => line.GetProperty("lines").GetInt64()));

        using var flooded = new GatedOutput();
        await using var program = new WebLog(flooded, Routes, capacity: 2);
        try
        {
            Request(program, "first");
            await flooded.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < 5000; i++)
            {
                program.Program(Agni.Runtime.ProgramLogLine.Of("Flood", ["text", Hostile], "first", "GET /orders/{id}"));
            }

            Request(program, "second");
            program.Security(SecurityEventKind.FailedLogin, null, "visitor");
            Check.Equal(0L, program.LostSecurityEvents(SecurityEventKind.FailedLogin));
        }
        finally
        {
            flooded.Release();
        }

        Check.True(await program.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] kept = Lines(flooded);
        Check.Equal(2, kept.Count(line => line.GetProperty("kind").GetString() == "request"), "a flood of the program's own lines pushes no request out");
        Check.Equal(1, kept.Count(line => line.GetProperty("kind").GetString() == "failedLogin"), "a flood of the program's own lines pushes no failed login out");
        Check.Equal(2, kept.Count(line => line.GetProperty("kind").GetString() == "log"));
    }

    [Test]
    private static async Task BrokenAndClosedOutputsCountLoss(CancellationToken cancellationToken)
    {
        foreach (bool closed in new[] { false, true })
        {
            using MemoryStream output = closed ? new MemoryStream() : new BrokenOutput();
            if (closed)
            {
                output.Close();
            }

            await using var log = new WebLog(output, Routes);
            log.Security(SecurityEventKind.FailedLogin, "/orders/{id}", "one");
            log.Security(SecurityEventKind.FailedLogin, "/orders/{id}", "one");
            Request(log, "first");
            Check.True(!await log.StopAsync(cancellationToken).ConfigureAwait(false), "output failed");
            Request(log, "late");
            Check.Equal(4L, log.LostLines);
            Check.Equal(2L, log.LostSecurityEvents(SecurityEventKind.FailedLogin));
        }
    }

    [Test]
    private static async Task ShutdownDeadlineCountsPendingWorkEvenWhenOutputIgnoresCancellation(CancellationToken cancellationToken)
    {
        using var output = new GatedOutput();
        await using var log = new WebLog(output, Routes, shutdownLimit: TimeSpan.FromMilliseconds(100));
        try
        {
            Request(log, "first");
            await output.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
            Request(log, "queued");
            log.Security(SecurityEventKind.BrokenRequest, null, "visitor");
            Task<bool> shutdown = log.StopAsync(cancellationToken);
            Check.True(!await shutdown.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false), "deadline expired");
            Check.Equal(3L, log.LostLines);
            Check.Equal(1L, log.LostSecurityEvents(SecurityEventKind.BrokenRequest));
        }
        finally
        {
            output.Release();
        }

        await output.Finished.WaitAsync(cancellationToken).ConfigureAwait(false);
        Check.True(!await log.StopAsync(cancellationToken).ConfigureAwait(false), "repeated shutdown returns the same result");
    }

    [Test]
    private static async Task SecurityWindowsGroupByKindRouteAndVisitor(CancellationToken cancellationToken)
    {
        var clock = new TestClock();
        using var output = new MemoryStream();
        await using var log = new WebLog(output, Routes, clock);
        log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "visitor");
        clock.Advance(TimeSpan.FromSeconds(59));
        log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "visitor");
        log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "visitor");
        log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "other");
        log.Security(SecurityEventKind.RefusedAccess, null, "visitor");
        foreach (SecurityEventKind kind in Enum.GetValues<SecurityEventKind>().Where(kind => kind != SecurityEventKind.RefusedAccess))
        {
            log.Security(kind, "/orders/{id}", "visitor");
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        log.Security(SecurityEventKind.RefusedAccess, "/orders/{id}", "visitor");
        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = Lines(output);
        Check.Equal(11, lines.Length);
        Check.Equal(7, lines.Select(line => line.GetProperty("kind").GetString()).Distinct().Count());
        JsonElement[] grouped = [.. lines.Where(line => line.GetProperty("kind").GetString() == "refusedAccess"
            && line.GetProperty("route").GetString() == "/orders/{id}"
            && line.GetProperty("visitorNumber").GetString() == "visitor")];
        Check.Equal(3, grouped.Length);
        foreach ((int index, long count, int seconds) in new[] { (0, 1L, 0), (1, 2L, 59), (2, 1L, 60) })
        {
            Check.Equal(count, grouped[index].GetProperty("count").GetInt64());
            Check.Equal(DateTimeOffset.UnixEpoch.AddSeconds(seconds), grouped[index].GetProperty("time").GetDateTimeOffset());
        }
    }

    [Test]
    private static async Task AFirstEventIsWrittenAtOnceAndRepeatsWhenTheWindowEnds(CancellationToken cancellationToken)
    {
        var clock = new TestClock();
        using var output = new GatedOutput();
        output.Release();
        await using var log = new WebLog(output, Routes, clock);
        log.Security(SecurityEventKind.SessionsEnded, null, "visitor");
        Check.True(await output.Writes.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false), "first event");
        log.Security(SecurityEventKind.SessionsEnded, null, "visitor");
        log.Security(SecurityEventKind.SessionsEnded, null, "visitor");
        clock.Advance(TimeSpan.FromMinutes(1));
        Check.True(await output.Writes.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false), "repeats");
        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = Lines(output);
        Check.Equal(2, lines.Length);
        Check.Equal(1L, lines[0].GetProperty("count").GetInt64());
        Check.Equal(2L, lines[1].GetProperty("count").GetInt64());
    }

    [Test]
    private static async Task AFullQueueCountsAllEventsInADroppedWindow(CancellationToken cancellationToken)
    {
        var clock = new TestClock();
        using var output = new GatedOutput();
        await using var log = new WebLog(output, Routes, clock, capacity: 1);
        try
        {
            Request(log, "first");
            await output.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
            Request(log, "queued");
            log.Security(SecurityEventKind.FailedLogin, null, "visitor");
            log.Security(SecurityEventKind.FailedLogin, null, "visitor");
            clock.Advance(TimeSpan.FromMinutes(1));
            log.Security(SecurityEventKind.FailedLogin, null, "visitor");
            log.Security(SecurityEventKind.KeyOrPasswordChanged, null, "visitor");
            log.Security(SecurityEventKind.SessionsEnded, null, "visitor");
            Check.Equal(3L, log.LostLines);
            Check.Equal(3L, log.LostSecurityEvents(SecurityEventKind.FailedLogin));
        }
        finally
        {
            output.Release();
        }

        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = Lines(output);
        Check.Equal(3L, lines.Single(line => line.GetProperty("kind").GetString() == "lostLogs")
            .GetProperty("securityEvents").GetProperty("failedLogin").GetInt64());
        foreach (string kind in new[] { "keyOrPasswordChanged", "sessionsEnded" })
        {
            Check.Equal(1L, lines.Single(line => line.GetProperty("kind").GetString() == kind).GetProperty("count").GetInt64());
        }
    }

    [Test]
    private static async Task ExcessVisitorsAreCountedBySecurityKind(CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await using var log = new WebLog(output, Routes, new TestClock(), securityCapacity: 1, rareSecurityCapacity: 1);
        log.Security(SecurityEventKind.RefusedAccess, null, "retained");
        foreach (SecurityEventKind kind in Enum.GetValues<SecurityEventKind>())
        {
            for (int visitor = 0; visitor < 100; visitor++)
            {
                log.Security(kind, null, "other-" + visitor);
            }

            bool rare = kind is SecurityEventKind.KeyOrPasswordChanged or SecurityEventKind.SessionsEnded;
            Check.Equal(rare ? 99L : 100L, log.LostSecurityEvents(kind));
        }

        log.Security(SecurityEventKind.RefusedAccess, null, "retained");
        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        Check.Equal(698L, log.LostLines);
        JsonElement[] lines = Lines(output);
        Check.Equal(2L, lines.Where(line => line.GetProperty("kind").GetString() == "refusedAccess")
            .Sum(line => line.GetProperty("count").GetInt64()));
        Check.Equal(698L, lines.Where(line => line.GetProperty("kind").GetString() == "lostLogs")
            .SelectMany(line => line.GetProperty("securityEvents").EnumerateObject())
            .Sum(eventCount => eventCount.Value.GetInt64()));
        Check.True(lines.Count(line => line.GetProperty("kind").GetString() == "lostLogs") <= 2,
            "one loss report at once and one at shutdown while the clock stands still");
    }

    [Test]
    private static async Task WindowsEndingTogetherWaitForRoomInTheQueue(CancellationToken cancellationToken)
    {
        var clock = new TestClock();
        using var output = new GatedOutput();
        await using var log = new WebLog(output, Routes, clock, capacity: 4);
        output.Release();
        for (int visitor = 0; visitor < 10; visitor++)
        {
            log.Security(SecurityEventKind.FailedLogin, null, "visitor-" + visitor);
            log.Security(SecurityEventKind.FailedLogin, null, "visitor-" + visitor);
            Check.True(await output.Writes.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false), "first event");
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        Check.True(await output.Writes.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false), "repeats");
        Request(log, "kept");
        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        Check.Equal(0L, log.LostLines);
        Check.Equal(21, Lines(output).Length);
    }

    [Test]
    private static async Task LoggingContinuesAfterAnInterruptedOutput(CancellationToken cancellationToken)
    {
        foreach (int failures in new[] { 1, 2 })
        {
            using var output = new InterruptedOutput(failures);
            await using var log = new WebLog(output, Routes);
            Request(log, "interrupted");
            await output.Recovered.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            Request(log, "after");
            Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
            Check.Equal(1L, log.LostLines);
            string[] text = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Check.Equal(failures + 2, text.Length);
            JsonElement[] lines = [.. text.Skip(failures).Select(line => JsonSerializer.Deserialize<JsonElement>(line))];
            Check.Equal(1L, lines[0].GetProperty("lines").GetInt64());
            Check.Equal("after", lines[1].GetProperty("requestNumber").GetString());
        }
    }

    internal static JsonElement[] Lines(MemoryStream output) =>
        [.. Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))];

    private static void Request(WebLog log, string number) =>
        log.Request("/orders/{id}", "GET", 200, TimeSpan.Zero, number);
}
