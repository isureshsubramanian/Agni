namespace Agni.Web;

internal sealed record RouteMatch(WebRoute? Route, IReadOnlyDictionary<string, string> PathValues, IReadOnlyList<string> Allowed);
