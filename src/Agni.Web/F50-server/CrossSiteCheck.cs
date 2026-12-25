using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class CrossSiteCheck
{
    public static SessionUse Judge(HttpRequest request, IReadOnlyList<string> siteNames, IReadOnlyList<string> otherSites)
    {
        string site = request.Headers["Sec-Fetch-Site"].ToString();
        string origin = request.Headers.Origin.ToString();
        bool known = origin.Length > 0 && otherSites.Contains(origin, StringComparer.Ordinal);
        bool same = origin.Length > 0 && siteNames.Any(name => string.Equals(origin, "https://" + name, StringComparison.Ordinal));
        if (request.Method is "GET" or "HEAD")
        {
            bool fromOwnSite = site is "" or "same-origin" or "none";
            bool opened = string.Equals(site, "cross-site", StringComparison.Ordinal)
                && string.Equals(request.Headers["Sec-Fetch-Mode"], "navigate", StringComparison.Ordinal)
                && string.Equals(request.Headers["Sec-Fetch-Dest"], "document", StringComparison.Ordinal);
            bool foreign = (!fromOwnSite && !known && !opened) || (origin.Length > 0 && !same && !known);
            return foreign ? SessionUse.Dropped : opened && !known ? SessionUse.Opened : SessionUse.Allowed;
        }

        if (known)
        {
            return SessionUse.Allowed;
        }

        if (site.Length > 0)
        {
            return site is "same-origin" or "none" ? SessionUse.Allowed : SessionUse.Refused;
        }

        if (origin.Length > 0)
        {
            return same ? SessionUse.Allowed : SessionUse.Refused;
        }

        return SessionUse.Dropped;
    }

    public static WebFailureException Refused() =>
        new(403, "cross-site", "Changes from other sites are refused; list the site under other_sites if it is yours");
}
