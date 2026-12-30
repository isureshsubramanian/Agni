using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;

namespace Agni.Observability;

internal static class LocalOperation
{
    private static class Provider
    {
        internal static readonly Meter Meter = new(Signals.Name);
        internal static readonly ActivitySource Source = new(Signals.Name);
    }

    internal static OperationMeasurements? For(string operation) => OperationMeasurements.Create(() => new(
        operation,
        Provider.Meter.CreateCounter<long>("agni." + operation + ".count", "{operation}"),
        Provider.Meter.CreateHistogram<double>("agni." + operation + ".duration", "s"),
        Provider.Source, OperationEvents.Log,
        (outcome, seconds) => OperationEvents.Log.Completed(operation, outcome, seconds)));
}

[EventSource(Name = Signals.Events)]
internal sealed class OperationEvents : EventSource
{
    internal static readonly OperationEvents Log = new();

    private OperationEvents() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Completed(string operation, string outcome, double seconds)
    {
        if (IsEnabled())
        {
            WriteEvent(1, operation, outcome, seconds);
        }
    }
}
