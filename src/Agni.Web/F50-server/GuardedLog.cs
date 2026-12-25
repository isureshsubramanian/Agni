namespace Agni.Web;

internal sealed class GuardedLog(IRequestLog log, TimeProvider clock) : IRequestLog
{
    private int _lost;

    public void Write(RequestLogLine line) => Try(() => log.Write(line));

    public void Write(RefusedSummaryLine line) => Try(() => log.Write(line));

    private void Try(Action write)
    {
        int lost = Interlocked.Exchange(ref _lost, 0);
        try
        {
            if (lost > 0)
            {
                log.Write(new RequestLogLine(clock.GetUtcNow(), "server", null, 0, 0, string.Empty, null, "log-lost", lost + " log lines could not be written"));
                lost = 0;
            }

            write();
        }
        catch (Exception)
        {
            Interlocked.Add(ref _lost, lost + 1);
        }
    }
}
