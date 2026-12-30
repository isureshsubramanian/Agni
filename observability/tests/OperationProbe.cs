using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;

namespace Agni.TestRunner;

internal sealed class OperationProbe : IDisposable
{
    private readonly MeterListener meter = new();
    private readonly ActivityListener listener;
    private readonly Events events = new();
    private readonly ConcurrentQueue<string> counts = new();
    private readonly ConcurrentQueue<string> durations = new();

    internal ConcurrentQueue<Activity> Traces { get; } = new();

    internal OperationProbe(string component)
    {
        meter.InstrumentPublished = (instrument, observer) =>
        {
            if (instrument.Meter.Name == component)
            {
                observer.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            counts.Enqueue(value == 1 ? instrument.Name + "/" + Outcome(tags) : "bad count"));
        meter.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            durations.Enqueue(value >= 0 && double.IsFinite(value) && instrument.Unit == "s"
                ? instrument.Name + "/" + Outcome(tags) : "bad duration"));
        meter.Start();
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == component,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = Traces.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
    }

    private static string Outcome(ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        tags is [{ Key: "outcome", Value: string outcome }] ? outcome : "unexpected tag";

    internal void Expect(params (string Operation, string Outcome)[] expected)
    {
        Check.SameItems(expected.Select(row => "agni." + row.Operation + ".count/" + row.Outcome), counts);
        Check.SameItems(expected.Select(row => "agni." + row.Operation + ".duration/" + row.Outcome), durations);
        Check.SameItems(expected, Traces.Select(trace => (trace.OperationName, Outcome([.. trace.TagObjects]))));
        Check.SameItems(expected, events.Seen);
    }

    public void Dispose()
    {
        listener.Dispose();
        meter.Dispose();
        events.Dispose();
    }

    private sealed class Events : EventListener
    {
        internal ConcurrentQueue<(string, string)> Seen { get; } = new();

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name is "Agni-Web" or "Agni-Sql" or "Agni-Runtime")
            {
                EnableEvents(eventSource, EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs data) =>
            Seen.Enqueue(data.EventId == 1 && data.Payload is [string operation, string outcome, double seconds] && seconds >= 0
                ? (operation, outcome) : ("invalid", "unexpected payload"));
    }
}
