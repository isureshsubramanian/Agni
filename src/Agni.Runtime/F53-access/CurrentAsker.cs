namespace Agni.Runtime;

public static class CurrentAsker
{
    private static readonly AsyncLocal<WebAsking?> s_asking = new();

    internal static WebAsking? Now => s_asking.Value;

    public static void Enter(WebCall call, string route)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(route);
        s_asking.Value = new WebAsking(route, call.Caller ?? WebCaller.Nobody);
    }

    public static string RouteShape(string method, IReadOnlyList<WebPiece> pieces)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(pieces);
        return method + " " + (pieces.Count == 0 ? "/" : string.Concat(pieces.Select(static piece => piece.IsValue ? "/{}" : "/" + piece.Text)));
    }
}
