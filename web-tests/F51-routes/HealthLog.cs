namespace Agni.Web.Tests.Routes;

internal sealed class HealthLog : IRequestLog
{
    public List<RequestLogLine> Lines { get; } = [];

    public void Write(RequestLogLine line)
    {
        lock (Lines)
        {
            Lines.Add(line);
        }
    }

    public void Write(RefusedSummaryLine line)
    {
    }
}
