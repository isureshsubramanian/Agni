using Agni.Runtime;

namespace Agni.Web;

internal static class CompiledRoutes
{
    public static IReadOnlyList<WebRoute> From(IReadOnlyList<Agni.Runtime.WebRoute> routes, Action<long, WebCall> read, Action<long, object?, WebCall> write, object? database, object? settings) =>
        [.. routes.Select(route => From(route, new RouteParts(read, write, route.Inputs, database, settings)))];

    private static WebRoute From(Agni.Runtime.WebRoute route, RouteParts parts)
    {
        string[] query = [.. route.QueryNames];
        string address = route.Address + (query.Length == 0 ? string.Empty : "?" + string.Join('&', query));
        BodyKind body = route.Inputs.Any(static input => input.Source == WebInputSource.Upload) ? BodyKind.File : route.Body switch
        {
            WebInputSource.Json => BodyKind.Json,
            WebInputSource.Form => BodyKind.Form,
            _ => BodyKind.None,
        };
        List<RouteInput> inputs = [.. route.Inputs.Where(static input => input.Source is not (WebInputSource.Service or WebInputSource.Page)).Select(Input)];
        return new WebRoute(route.Number, route.Method, address, Access(route.Access), inputs, body, route.NeedsFresh, route.NeedsDevice, Limits(route.Limits), route, parts);
    }

    private static RouteInput Input(WebInput input) => input.Source switch
    {
        WebInputSource.Path => new RouteInput(input.Key, InputPlace.Path, new ValueShape(ValueKind.Text)),
        WebInputSource.Query => new RouteInput(input.Key, InputPlace.Query, new ValueShape(ValueKind.Text, Optional: input.IsOptional)),
        WebInputSource.Header => new RouteInput(input.Key, InputPlace.Header, new ValueShape(ValueKind.Text, Optional: input.IsOptional)),
        _ => new RouteInput(input.Name, InputPlace.Body, new ValueShape(ValueKind.Text, Record: new Dictionary<string, ValueShape>())),
    };

    internal static AccessRule Access(IReadOnlyList<WebAccess> access) => new(
        Public: access.Any(static rule => rule.Kind == WebAccessKind.Public),
        SignedIn: access.Any(static rule => rule.Kind == WebAccessKind.SignedIn),
        Roles: [.. access.Where(static rule => rule.Kind == WebAccessKind.Role).Select(static rule => rule.Case)],
        Keys: access.Any(static rule => rule.Kind == WebAccessKind.Key) ? [.. access.Where(static rule => rule.Kind == WebAccessKind.Key).Select(static rule => rule.Case)] : null);

    private static RouteLimits? Limits(WebLimits limits)
    {
        if (limits == WebLimits.Default)
        {
            return null;
        }

        RouteLimits most = RouteLimits.Highest;
        return new RouteLimits(
            Math.Clamp(limits.BodyBytes, 1, most.Body),
            (int)Math.Clamp(limits.Seconds, 1, most.Seconds),
            (int)Math.Clamp(limits.PerMinute, 1, most.PerMinute),
            (int)Math.Clamp(limits.Rows, 1, most.Rows));
    }
}
