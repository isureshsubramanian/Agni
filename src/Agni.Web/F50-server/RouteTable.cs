namespace Agni.Web;

internal sealed class RouteTable
{
    private readonly (WebRoute Route, string[] Pieces)[] _routes;

    public RouteTable(IEnumerable<WebRoute> routes)
    {
        _routes = [.. routes.Select(static route => (route, WebRoute.PiecesOf(route.Address)))];
    }

    public RouteMatch Find(string[] pieces, string method)
    {
        var hits = new List<(WebRoute Route, string[] Pieces)>();
        foreach ((WebRoute route, string[] template) in _routes)
        {
            if (template.Length == pieces.Length && Fits(template, pieces))
            {
                hits.Add((route, template));
            }
        }

        if (hits.Count == 0)
        {
            return new RouteMatch(null, new Dictionary<string, string>(), []);
        }

        for (int at = 0; at < pieces.Length; at++)
        {
            if (hits.Any(hit => !WebRoute.IsPlaceholder(hit.Pieces[at])))
            {
                hits.RemoveAll(hit => WebRoute.IsPlaceholder(hit.Pieces[at]));
            }
        }

        var allowed = hits.Select(static hit => hit.Route.Method).Distinct(StringComparer.Ordinal).ToList();
        if (allowed.Contains("GET", StringComparer.Ordinal))
        {
            allowed.Add("HEAD");
        }

        allowed.Add("OPTIONS");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        (WebRoute Route, string[] Pieces) found = hits.FirstOrDefault(hit => string.Equals(hit.Route.Method, method, StringComparison.Ordinal));
        if (found.Route is not null)
        {
            for (int at = 0; at < pieces.Length; at++)
            {
                if (WebRoute.IsPlaceholder(found.Pieces[at]))
                {
                    values[found.Pieces[at][1..^1]] = pieces[at];
                }
            }
        }

        return new RouteMatch(found.Route, values, allowed);
    }

    private static bool Fits(string[] template, string[] pieces)
    {
        for (int at = 0; at < template.Length; at++)
        {
            bool fits = WebRoute.IsPlaceholder(template[at]) ? pieces[at].Length > 0 : string.Equals(template[at], pieces[at], StringComparison.Ordinal);
            if (!fits)
            {
                return false;
            }
        }

        return true;
    }
}
