namespace Agni.Runtime;

internal static class WebRouteProblem
{
    public static string? Of(WebRoute route) =>
        route.Method is not ("GET" or "POST" or "PUT" or "DELETE") ? "the method is GET, POST, PUT or DELETE"
        : route.Pieces.Any(static piece => piece.Text.Length == 0) ? "a piece of the address is empty"
        : !IsAccess(route.Access) ? "who may call is not clear"
        : (route.NeedsFresh || route.NeedsDevice) && route.Access.Any(static term => term.Kind is WebAccessKind.Public or WebAccessKind.Key)
            ? "only a route for signed-in people has needs"
        : !IsWithin(route.Limits) ? "a limit is below 1 or above its maximum"
        : null;

    private static bool IsAccess(IReadOnlyList<WebAccess> access) =>
        access.Count > 0
        && (access.Count == 1 || access.All(static term => term.Kind != WebAccessKind.Public))
        && access.All(static term => term.Kind is WebAccessKind.Role or WebAccessKind.Key
            ? term.Choice.Length > 0 && term.Case.Length > 0
            : term.Choice.Length == 0 && term.Case.Length == 0);

    private static bool IsWithin(WebLimits limits) =>
        IsBetween(limits.BodyBytes, WebLimits.Most.BodyBytes) && IsBetween(limits.Seconds, WebLimits.Most.Seconds)
        && IsBetween(limits.Rows, WebLimits.Most.Rows) && IsBetween(limits.PerMinute, WebLimits.Most.PerMinute);

    private static bool IsBetween(long value, long most) => value >= 1 && value <= most;
}
