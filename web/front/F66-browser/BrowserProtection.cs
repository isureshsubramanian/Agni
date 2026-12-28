using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal static class BrowserProtection
{
    public static void AddHeaders(HttpResponse response, bool everybody)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers["X-Content-Type-Options"] = "nosniff";
    }

    public static Refusal? JudgeOrigin(HttpRequest request, int port) => null;
}
