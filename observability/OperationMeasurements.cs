using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;

namespace Agni.Observability;

internal enum OperationOutcome { Available, Unavailable, Refused, Cancelled, Completed, Failed }

internal sealed class OperationMeasurements(string operation, Counter<long> count, Histogram<double> duration,
    ActivitySource source, EventSource events, Action<string, double> completed)
{
    [ThreadStatic]
    private static bool notifying;

    internal bool Enabled => !notifying && (count.Enabled || duration.Enabled || source.HasListeners() || events.IsEnabled());

    internal static OperationMeasurements? Create(Func<OperationMeasurements> configure)
    {
        try
        {
            return configure();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    internal Scope? Begin(OperationOutcome initial = OperationOutcome.Failed)
    {
        if (!Enabled)
        {
            return null;
        }

        Activity? parent = Activity.Current;
        try
        {
            notifying = true;
            return new Scope(this, source.StartActivity(operation), initial);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Activity.Current = parent;
            return null;
        }
        finally
        {
            notifying = false;
        }
    }

    internal sealed class Scope(OperationMeasurements owner, Activity? activity, OperationOutcome initial) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private OperationOutcome outcome = initial;
        internal Activity? Trace { get; } = activity;

        internal void Finish(OperationOutcome result = OperationOutcome.Completed) => outcome = result;

        public void Dispose()
        {
            try
            {
                notifying = true;
                using (Trace)
                {
                    owner.Record(started, outcome, Trace);
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (Trace is not null && ReferenceEquals(Activity.Current, Trace))
                {
                    Activity.Current = Trace.Parent;
                }
            }
            finally
            {
                notifying = false;
            }
        }
    }

    private void Record(long start, OperationOutcome outcome, Activity? activity)
    {
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        string name = outcome switch
        {
            OperationOutcome.Available => "available",
            OperationOutcome.Refused => "refused",
            OperationOutcome.Cancelled => "cancelled",
            OperationOutcome.Completed => "completed",
            OperationOutcome.Failed => "failed",
            _ => "unavailable",
        };
        var tag = KeyValuePair.Create<string, object?>("outcome", name);
        activity?.SetTag("outcome", name);
        count.Add(1, tag);
        duration.Record(seconds, tag);
        completed(name, seconds);
    }
}
