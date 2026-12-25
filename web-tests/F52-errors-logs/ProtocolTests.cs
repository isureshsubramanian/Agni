using System.Diagnostics.Metrics;
using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Web.Tests.ErrorsLogs;

internal static class ProtocolTests
{
    private static readonly string[] UnexpectedFields = ["type", "title", "status", "number"];

    [Test]
    private static async Task ExpectedProblemsIncludeDetailsAndFieldErrors(CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        string hostile = LogTests.Hostile;
        await ProblemWriter.WriteAsync(output, 422, hostile, "urn:agni:validation", hostile,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [hostile] = [hostile, "second"] },
            cancellationToken).ConfigureAwait(false);

        JsonElement problem = LogTests.Lines(output).Single();
        Check.Equal("application/problem+json", ProblemWriter.ContentType);
        Check.Equal("urn:agni:validation", problem.GetProperty("type").GetString());
        Check.Equal(422, problem.GetProperty("status").GetInt32());
        Check.Equal(hostile, problem.GetProperty("title").GetString());
        Check.Equal(hostile, problem.GetProperty("detail").GetString());
        Check.Equal(hostile, problem.GetProperty("errors").GetProperty(hostile)[0].GetString());
        Check.Equal("second", problem.GetProperty("errors").GetProperty(hostile)[1].GetString());
    }

    [Test]
    private static async Task UnexpectedProblemsExposeOnlyGenericFieldsAndANewNumber(CancellationToken cancellationToken)
    {
        const string reason = "System.InvalidOperationException: private message at private.cs:123";
        using var output = new MemoryStream();
        await using var log = new WebLog(output, new WebRoutes([]));
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < 2; index++)
        {
            using var body = new MemoryStream();
            await ProblemWriter.WriteUnexpectedAsync(body, log, reason, cancellationToken).ConfigureAwait(false);
            JsonElement problem = LogTests.Lines(body).Single();
            Check.SameItems(UnexpectedFields, problem.EnumerateObject().Select(field => field.Name));
            Check.Equal("about:blank", problem.GetProperty("type").GetString());
            Check.Equal("Internal Server Error", problem.GetProperty("title").GetString());
            Check.Equal(500, problem.GetProperty("status").GetInt32());
            string number = problem.GetProperty("number").GetString()!;
            Check.True(Guid.TryParseExact(number, "N", out Guid parsed) && parsed != Guid.Empty && numbers.Add(number), "fresh random number");
        }

        Check.True(await log.StopAsync(cancellationToken).ConfigureAwait(false), "output drained");
        JsonElement[] lines = LogTests.Lines(output);
        Check.SameItems(numbers, lines.Select(line => line.GetProperty("number").GetString()!));
        Check.True(lines.All(line => line.GetProperty("reason").GetString() == reason), "private diagnostic is in the log");
    }

    [Test]
    private static Task ValidTraceHeadersPropagateTheTraceAndCreateALocalParent(CancellationToken cancellationToken)
    {
        const string trace = "4bf92f3577b34da6a3ce929d0e0e4736";
        const string parent = "00f067aa0ba902b7";
        foreach ((string version, string flags, string suffix, string expectedFlags) in new[]
        {
            ("00", "00", "", "00"), ("00", "ff", "", "01"),
            ("01", "fe", "", "00"), ("01", "03", "-future-data", "01"),
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestTrace context = RequestTrace.Start($"{version}-{trace}-{parent}-{flags}{suffix}");
            string[] outgoing = context.OutgoingTraceparent.Split('-');
            Check.Equal(parent, context.IncomingParentId);
            Check.Equal(trace, context.TraceId);
            Check.Equal("00", outgoing[0]);
            Check.Equal(trace, outgoing[1]);
            Check.Equal(16, outgoing[2].Length);
            Check.True(outgoing[2] != parent && outgoing[2] != new string('0', 16), "new nonzero parent");
            Check.Equal(expectedFlags, outgoing[3]);
            Check.Equal(trace, RequestTrace.Start(context.OutgoingTraceparent).TraceId);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task InvalidTraceHeadersRestartTheTrace(CancellationToken cancellationToken)
    {
        const string trace = "4bf92f3577b34da6a3ce929d0e0e4736";
        const string parent = "00f067aa0ba902b7";
        string valid = $"00-{trace}-{parent}-01";
        var requestNumbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? header in new[]
        {
            null, "", valid[..54], valid + "-extra", " " + valid, valid + "\r\n", valid + "," + valid,
            $"ff-{trace}-{parent}-01", $"0G-{trace}-{parent}-01", $"00-{trace.ToUpperInvariant()}-{parent}-01",
            $"00-{trace}-{parent}-0A", $"00-{trace}-{parent}-0z", $"00-{new string('0', 32)}-{parent}-01",
            $"00-{trace}-{new string('0', 16)}-01", $"00-{trace}_{parent}-01",
            $"01-{trace}-{parent}-01suffix", $"01-{trace}-{parent}-01-\n",
            $"01-{trace}-{parent}-01-extra,{valid}",
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestTrace context = RequestTrace.Start(header);
            Check.True(context.IncomingParentId is null && context.TraceId != trace, header ?? "missing");
            Check.True(requestNumbers.Add(context.RequestNumber), "a locally generated request number");
            Check.Equal(context.TraceId, RequestTrace.Start(context.OutgoingTraceparent).TraceId);
        }

        Check.True(RequestTrace.Start(valid).RequestNumber != RequestTrace.Start(valid).RequestNumber,
            "the same caller trace does not reuse request numbers");
        return Task.CompletedTask;
    }

    [Test]
    private static Task MetricsUseOnlyConfiguredRoutesAndTimeProviderDurations(CancellationToken cancellationToken)
    {
        var clock = new TestClock();
        var counts = new List<(string Name, string? Route, long Value)>();
        var durations = new List<(string? Route, double Value)>();
        using var metrics = new RequestMetrics(new WebRoutes(["/items/{id}"]), clock);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == RequestMetrics.MeterName)
                {
                    current.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            Check.Equal("http.route", tags[0].Key);
            Check.Equal(1, tags.Length);
            counts.Add((instrument.Name, (string?)tags[0].Value, value));
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            Check.Equal("agni.web.request.duration", instrument.Name);
            Check.Equal("ms", instrument.Unit);
            durations.Add(((string?)tags[0].Value, value));
        });
        listener.Start();

        foreach ((string route, int status) in new[] { ("/items/{id}", 200), ("/items/42?secret=yes", 404), ("/other", 500) })
        {
            cancellationToken.ThrowIfCancellationRequested();
            long started = metrics.Start();
            clock.Advance(TimeSpan.FromMilliseconds(25));
            Check.Equal(TimeSpan.FromMilliseconds(25), metrics.Complete(route, status, started));
        }

        Check.Equal(3, counts.Count(point => point.Name == "agni.web.requests" && point.Value == 1));
        Check.Equal(2, counts.Count(point => point.Name == "agni.web.errors" && point.Route == WebRoutes.Unmatched && point.Value == 1));
        Check.Equal(2, counts.Select(point => point.Route).Distinct().Count());
        Check.Equal(3, durations.Count);
        Check.True(durations.All(point => point.Value == 25), "histogram uses elapsed milliseconds");
        Check.Equal(2, durations.Count(point => point.Route == WebRoutes.Unmatched));
        return Task.CompletedTask;
    }
}
