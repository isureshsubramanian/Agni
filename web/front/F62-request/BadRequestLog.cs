using AgniWatch;
using AgniWatch.Live;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class BadRequestLog(IEventLog log, VisitorLimits limits, LiveMeter meter) : IObserver<KeyValuePair<string, object?>>
{
    public const string EventName = "Microsoft.AspNetCore.Server.Kestrel.BadRequest";

    public void OnNext(KeyValuePair<string, object?> entry)
    {
        if (entry.Value is IFeatureCollection features &&
            features.Get<IHttpResponseFeature>() is not { HasStarted: true } &&
            features.Get<IBadRequestExceptionFeature>()?.Error is BadHttpRequestException problem)
        {
            System.Net.IPAddress? from = features.Get<IHttpConnectionFeature>()?.RemoteIpAddress;
            _ = limits.Enter(from, "");
            meter.Count(LiveMeter.Other, LiveResult.Refused, TimeSpan.Zero);
            log.Write(new Happening(Events.RequestNotClear) { From = from?.ToString() ?? "", Status = problem.StatusCode, Detail = "Kestrel refused the request" });
        }
    }

    public void OnError(Exception error) =>
        log.Write(new Happening(Events.ProgramFailed) { Detail = "Kestrel request diagnostics failed" });

    public void OnCompleted()
    {
    }
}
