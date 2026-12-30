using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal static class SignOutCleaner
{
    public const string ClearSiteDataValue = "\"cookies\", \"storage\", \"cache\"";

    public static void Clear(HttpResponse response, IEnumerable<string> cookieNames, CookieSameSite sameSite = CookieSameSite.Lax)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(cookieNames);
        Clear(response, cookieNames.Select(name => (name, sameSite)));
    }

    public static void Clear(HttpResponse response, IEnumerable<(string Name, CookieSameSite SameSite)> cookies)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(cookies);

        List<(string Name, CookieSameSite SameSite)> items = [.. cookies];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach ((string name, CookieSameSite sameSite) in items)
        {
            if (seen.Add(name))
            {
                CookieMaker.Delete(response, name, sameSite);
            }
        }

        response.Headers["Clear-Site-Data"] = ClearSiteDataValue;
        response.Headers.CacheControl = "no-store";
    }
}
