namespace Agni.Web.Tests.Accounts;

internal sealed class QuietLog : IRequestLog
{
    public void Write(RequestLogLine line)
    {
    }

    public void Write(RefusedSummaryLine line)
    {
    }
}
