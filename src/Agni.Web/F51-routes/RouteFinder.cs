using Agni.Runtime;
using CompiledRoute = Agni.Runtime.WebRoute;

namespace Agni.Web;

internal sealed class RouteFinder
{
    private const string Options = "OPTIONS";

    private readonly WebRoute[] _routes;

    private readonly WebRouteMatcher _matcher;

    public RouteFinder(IEnumerable<WebRoute> routes)
    {
        _routes = [.. routes];
        _matcher = new WebRouteMatcher(_routes.Select(static (route, number) => ShapeOf(route, number)));
    }

    public RouteMatch Find(string path, string method)
    {
        WebMatch match = _matcher.Match(method, path);
        if (match.Outcome == WebMatchOutcome.NotFound)
        {
            return new RouteMatch(null, new Dictionary<string, string>(), []);
        }

        if (match.Outcome == WebMatchOutcome.WrongMethod)
        {
            return new RouteMatch(null, new Dictionary<string, string>(), [.. match.Allowed, Options]);
        }

        WebRoute found = _routes[match.Number];
        IReadOnlyList<WebPiece> pieces = match.Route!.Pieces;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        int next = 0;
        foreach (WebPiece piece in pieces.Where(static piece => piece.IsValue))
        {
            values[piece.Text] = PercentText.TryDecode(match.Values[next++], plusIsSpace: false, out string? decoded) ? decoded : throw AddressReader.Unclear();
        }

        return new RouteMatch(found, values, [.. match.Allowed, Options]);
    }

    private static CompiledRoute ShapeOf(WebRoute route, int number) =>
        new(number, route.Method, PiecesOf(route), [], [new WebAccess(WebAccessKind.Public, string.Empty, string.Empty)], false, false, WebLimits.Default, route.Name, new SourceLocation(route.Name, 1, 1));

    private static WebPiece[] PiecesOf(WebRoute route) =>
        route.Compiled is { } compiled
            ? [.. compiled.Pieces]
            : [.. WebRoute.PiecesOf(route.Address).Select(static piece => WebRoute.IsPlaceholder(piece) ? new WebPiece(piece[1..^1], IsValue: true) : new WebPiece(piece, IsValue: false))];
}
