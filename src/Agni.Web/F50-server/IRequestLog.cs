namespace Agni.Web;

public interface IRequestLog
{
    void Write(RequestLogLine line);

    void Write(RefusedSummaryLine line);
}
