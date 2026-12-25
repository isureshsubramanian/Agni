using System.Diagnostics.Metrics;

namespace Agni.Web;

public sealed class RequestMetrics : IDisposable
{
    public const string MeterName = "Agni.Web";

    private readonly WebRoutes routes;
    private readonly TimeProvider time;
    private readonly Meter meter = new(MeterName);
    private readonly Counter<long> requests;
    private readonly Counter<long> errors;
    private readonly Histogram<double> duration;

    public RequestMetrics(WebRoutes routes, TimeProvider? timeProvider = null)
    {
        this.routes = routes;
        time = timeProvider ?? TimeProvider.System;
        requests = meter.CreateCounter<long>("agni.web.requests", "{request}");
        errors = meter.CreateCounter<long>("agni.web.errors", "{request}");
        duration = meter.CreateHistogram<double>("agni.web.request.duration", "ms");
    }

    public long Start() => time.GetTimestamp();

    public TimeSpan Complete(string? matchedRoutePattern, int status, long started)
    {
        TimeSpan elapsed = time.GetElapsedTime(started);
        var route = new KeyValuePair<string, object?>("http.route", routes.Resolve(matchedRoutePattern));
        requests.Add(1, route);
        if (status >= 400)
        {
            errors.Add(1, route);
        }

        duration.Record(elapsed.TotalMilliseconds, route);
        return elapsed;
    }

    public void Dispose() => meter.Dispose();
}
