using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class CookieReader
{
    public const string SessionCookie = "__Host-session";

    public static string? One(HttpRequest request, string name)
    {
        string? found = null;
        foreach (string? line in request.Headers.Cookie)
        {
            foreach (string part in (line ?? string.Empty).Split(';'))
            {
                int equals = part.IndexOf('=', StringComparison.Ordinal);
                if (equals < 0 || !string.Equals(part[..equals].Trim(' ', '\t'), name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (found is not null)
                {
                    return null;
                }

                found = Uri.UnescapeDataString(part[(equals + 1)..].Trim(' ', '\t'));
            }
        }

        return found;
    }
}
