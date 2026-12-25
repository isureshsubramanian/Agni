namespace Agni.Web;

public sealed record WebRoute(
    long Number,
    string Method,
    string Address,
    AccessRule? Access,
    IReadOnlyList<RouteInput>? Inputs = null,
    BodyKind Body = BodyKind.None,
    bool Fresh = false,
    bool Device = false,
    RouteLimits? Limits = null,
    Agni.Runtime.WebRoute? Compiled = null,
    RouteParts? Parts = null)
{
    public string Name => Method + " " + Address;

    public string PathTemplate => Address.Split('?')[0];

    public IReadOnlyList<RouteInput> AllInputs => Inputs ?? [];

    public static string[] PiecesOf(string address)
    {
        string path = address.Split('?')[0];
        return path == "/" ? [] : path[1..].Split('/');
    }

    public static bool IsPlaceholder(string piece) => piece.Length > 2 && piece[0] == '{' && piece[^1] == '}';
}
