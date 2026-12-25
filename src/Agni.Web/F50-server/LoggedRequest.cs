namespace Agni.Web;

internal sealed class LoggedRequest
{
    public static readonly LoggedRequest Instance = new();

    private LoggedRequest()
    {
    }
}
