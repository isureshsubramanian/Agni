using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class BadRequestLog(IEventLog log) : IObserver<KeyValuePair<string, object?>>
{
    public const string EventName = "Microsoft.AspNetCore.Server.Kestrel.BadRequest";

    public void OnNext(KeyValuePair<string, object?> entry)
    {
        if (entry.Value is IFeatureCollection features &&
            features.Get<IHttpResponseFeature>() is not { HasStarted: true } &&
            features.Get<IBadRequestExceptionFeature>()?.Error is BadHttpRequestException problem)
        {
            log.Write(new Happening(Events.RequestNotClear) { From = features.Get<IHttpConnectionFeature>()?.RemoteIpAddress?.ToString() ?? "", Status = problem.StatusCode, Detail = "Kestrel refused the request" });
        }
    }

    public void OnError(Exception error) =>
        log.Write(new Happening(Events.ProgramFailed) { Detail = "Kestrel request diagnostics failed" });

    public void OnCompleted()
    {
    }
}
