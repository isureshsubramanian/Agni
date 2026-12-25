namespace Agni.Web;

public interface IWebLog
{
    void Request(string? matchedRoutePattern, string method, int status, TimeSpan duration,
        string requestNumber, string? userNumber = null);

    void Security(SecurityEventKind kind, string? matchedRoutePattern, string visitorNumber);

    void UnexpectedFailure(string errorNumber, string diagnosticReason);
}
