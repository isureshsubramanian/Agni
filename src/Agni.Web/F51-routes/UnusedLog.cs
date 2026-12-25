namespace Agni.Web;

internal sealed class UnusedLog : IRequestLog
{
    public static UnusedLog Instance { get; } = new();

    public void Write(RequestLogLine line)
    {
    }

    public void Write(RefusedSummaryLine line)
    {
    }
}
