using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Net;
using System.Text;
using Agni.TestRunner;

namespace Agni.Vault.Tests;

internal static class VaultTests
{
    private const string Identity = "scoped-fixture-identity";
    private const string Operation = "inventory";
    private const string Valid = """{"data":{"metadata":{"version":1,"deleted":false,"destroyed":false},"data":{"token":"test-first"}}}""";
    private static readonly Uri Vault = new("https://vault.invalid/");
    private static readonly Uri Target = new("https://inventory.invalid/ready");

    [Test]
    private static async Task ServiceAvailability(CancellationToken cancellationToken)
    {
        using var handler = ServiceCheck.Transport();
        Check.True(!handler.AllowAutoRedirect && !handler.UseCookies && !handler.UseProxy
            && handler.ActivityHeadersPropagator is null, "private transport");
        using var metrics = new MeterListener();
        List<string> counts = [];
        List<string> durations = [];
        metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Agni.Vault")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        metrics.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            Check.True(instrument.Name == "agni.vault.checks" && value == 1, "count only");
            counts.Add(Outcome(tags));
        });
        metrics.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            Check.True(instrument.Name == "agni.vault.duration" && value >= 0, "elapsed time only");
            durations.Add(Outcome(tags));
        });
        metrics.Start();
        using var log = new CompletionListener();
        var completed = new ConcurrentQueue<Activity>();
        using var traces = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Agni.Vault",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = completed.Enqueue,
        };
        ActivitySource.AddActivityListener(traces);

        static void RefuseSettings(Uri target, Uri vault, string entry)
        {
            try
            {
                using var invalid = ServiceCheck.ForStashr(Operation, target, vault, entry, Identity);
                Check.Fail("invalid settings accepted");
            }
            catch (ArgumentException error)
            {
                Check.DoesNotContain(Identity, error.Message);
            }
        }

        foreach (string entry in new[] { "", "/item", "../item", "one//two", "item?version=1", "other#x", "a%20b" })
        {
            RefuseSettings(Target, Vault, entry);
        }

        RefuseSettings(new Uri("http://inventory.invalid/"), Vault, "trial");
        RefuseSettings(Target, new Uri("http://vault.invalid/"), "trial");
        RefuseSettings(Target, new Uri("https://vault.invalid/unapproved"), "trial");
        RefuseSettings(new Uri("https://inventory.invalid/ready?target=other"), Vault, "trial");
        RefuseSettings(Vault, Vault, "trial");

        int reads = 0, calls = 0;
        int status = 200, response = 200;
        string body = Valid, expected = "test-first";
        using var check = new ServiceCheck(Operation, Target, new StashrSource(Vault, "trial/item", Identity,
            new HttpClient(new Endpoint(request =>
            {
                reads++;
                Check.True(request.RequestUri == new Uri(Vault, "v1/secret/data/trial/item")
                    && request.Headers.GetValues("X-Vault-Token").Single() == Identity
                    && request.Headers.Authorization is null, "vault identity stays at Stashr");
                if (status == 0)
                {
                    throw new HttpRequestException(Identity);
                }

                return new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
            }))), new HttpClient(new Endpoint(request =>
            {
                calls++;
                Check.True(request.RequestUri == Target && !request.Headers.Contains("X-Vault-Token")
                    && request.Headers.Authorization is { Scheme: "Bearer" } token
                    && token.Parameter == expected, "only the current service credential reaches the target");
                return new HttpResponseMessage((HttpStatusCode)response) { Content = new StringContent(Identity) };
            })));

        try
        {
            await check.IsAvailableAsync(Operation, new CancellationToken(canceled: true)).ConfigureAwait(false);
            Check.Fail("caller cancellation ignored");
        }
        catch (OperationCanceledException)
        {
            Check.True(reads == 0 && calls == 0, "cancelled before any I/O");
        }

        Check.True(!await check.IsAvailableAsync("Inventory", cancellationToken).ConfigureAwait(false)
            && reads == 0 && calls == 0, "unapproved name stops before any I/O");
        Check.True(await check.IsAvailableAsync(Operation, cancellationToken).ConfigureAwait(false), "current entry");
        body = Replace("test-first", "test-next");
        expected = "test-next";
        response = 204;
        Check.True(await check.IsAvailableAsync(Operation, cancellationToken).ConfigureAwait(false), "rotated entry");
        foreach (int code in new[] { 301, 401, 403, 404, 503, 0 })
        {
            status = code;
            Check.True(!await check.IsAvailableAsync(Operation, cancellationToken).ConfigureAwait(false), "vault refused");
        }

        status = 200;
        foreach (string invalid in new[]
        {
            "{}", "[", Replace("test-first", ""), Replace("test-first", "bad\\nheader"),
            Replace("false", "true"), Replace("1,", "0,"), Replace("\"token\":", "\"token\":\"a\",\"token\":"),
            Replace("test-first", new string('a', 5000)), Valid + new string(' ', 16384),
        })
        {
            body = invalid;
            Check.True(!await check.IsAvailableAsync(Operation, cancellationToken).ConfigureAwait(false), "invalid reply");
        }

        Check.Equal(2, calls, "no reuse of an earlier credential");
        body = Valid;
        expected = "test-first";
        foreach (int code in new[] { 302, 401, 503 })
        {
            response = code;
            Check.True(!await check.IsAvailableAsync(Operation, cancellationToken).ConfigureAwait(false), "service refused");
        }

        Check.True(reads == 20 && calls == 5, "one fresh read per check and no retries");
        Check.True(counts.Count == reads + 1 && counts[0] == "refused" && counts[1] == "available"
            && counts[2] == "available" && counts.Skip(3).All(x => x == "unavailable"), "bounded outcomes");
        Check.SameItems(counts, durations);
        Check.Equal(counts.Count, log.Records.Count);
        Check.Equal(counts.Count, completed.Count);
        int received = 0;
        foreach (string result in counts)
        {
            Check.True(log.Records.TryDequeue(out var record)
                && record is (1, "CheckCompleted", [string outcome, double elapsed])
                && outcome == result && elapsed >= 0, "local event includes only outcome and time");
            Activity trace = completed.TryDequeue(out var item) ? item : throw new CheckFailedException("missing trace");
            Check.Equal("vault.check", trace.OperationName);
            Check.Equal(result, Outcome(trace.TagObjects.ToArray()));
            Check.True(trace.Events.All(e => !e.Tags.Any()), "steps have no private fields");
            string[] steps = [.. trace.Events.Select(e => e.Name)];
            if (steps.Length != 0)
            {
                Check.SameItems(["credential.ready", "service.replied"], steps);
                received++;
            }

            Check.True(result != "available" || steps.Length == 2, "both steps traced on success");
            Check.True(result != "refused" || steps.Length == 0, "no activity milestones on refusal");
        }

        Check.Equal(calls, received, "only calls to the service have a reply milestone");
    }

    private sealed class CompletionListener : EventListener
    {
        public ConcurrentQueue<(int Id, string? Name, object?[] Payload)> Records { get; } = new();

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "Agni-Vault")
            {
                EnableEvents(eventSource, EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData) =>
            Records.Enqueue((eventData.EventId, eventData.EventName, eventData.Payload?.ToArray() ?? []));
    }

    private static string Replace(string old, string value) => Valid.Replace(old, value, StringComparison.Ordinal);

    private static string Outcome(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        Check.True(tags.Length == 1 && tags[0].Key == "outcome", "no identifying labels");
        return (string)tags[0].Value!;
    }

    private sealed class Endpoint(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.True(request.Method == HttpMethod.Get && request.Headers.CacheControl is { NoCache: true, NoStore: true },
                "read only, no cached result");
            return Task.FromResult(send(request));
        }
    }
}
