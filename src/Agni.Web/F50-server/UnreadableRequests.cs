using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Agni.Web;

internal sealed class UnreadableRequests(IRequestLog log, RefusedLog refused, TimeProvider clock) : IObserver<KeyValuePair<string, object?>>
{
    public const string EventName = "Microsoft.AspNetCore.Server.Kestrel.BadRequest";

    private const string Reason = "unreadable";

    public IDisposable Watch(DiagnosticListener server) =>
        server.Subscribe(this, static name => string.Equals(name, EventName, StringComparison.Ordinal));

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Value is not IFeatureCollection features || features.Get<IBadRequestExceptionFeature>()?.Error is not BadHttpRequestException problem || features.Get<LoggedRequest>() is not null)
        {
            return;
        }

        int status = problem.StatusCode;
        if (refused.ShouldWrite(refused: true, Reason + " " + status))
        {
            string detail = problem.Message.Split(':', '\'')[0].TrimEnd();
            log.Write(new RequestLogLine(clock.GetUtcNow(), "refused", null, status, 0, string.Empty, null, Reason, detail));
        }
    }
}
