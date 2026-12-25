namespace Agni.Web;

internal sealed class WebLogLines(IWebLog log) : IRequestLog
{
    private const string NoMethod = "-";

    public void Write(RequestLogLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Status == 0)
        {
            log.UnexpectedFailure(line.Number, line.Reason + " " + line.Detail);
            return;
        }

        int space = line.Route?.IndexOf(' ', StringComparison.Ordinal) ?? -1;
        string method = space < 0 ? NoMethod : line.Route![..space];
        string? pattern = space < 0 ? null : line.Route![(space + 1)..];
        log.Request(pattern, method, line.Status, TimeSpan.FromMilliseconds(line.Milliseconds), line.Number, line.User);
        if (Security(line) is { } kind)
        {
            log.Security(kind, pattern, line.User ?? line.Number);
        }

        if (line.Detail.Length > 0)
        {
            log.UnexpectedFailure(line.Number, line.Reason + ": " + line.Detail);
        }
    }

    public void Program(Agni.Runtime.ProgramLogLine line)
    {
        if (log is WebLog web)
        {
            web.Program(line);
        }
    }

    public void Write(RefusedSummaryLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        log.Security(SecurityEventKind.LimitReached, null, line.What);
    }

    private static SecurityEventKind? Security(RequestLogLine line) => line.Status switch
    {
        401 or 403 => SecurityEventKind.RefusedAccess,
        429 => SecurityEventKind.LimitReached,
        _ when line.Reason is "cross-site" => SecurityEventKind.CrossSiteRefusal,
        _ when line.Reason is "bad-request" => SecurityEventKind.BrokenRequest,
        _ => null,
    };
}
