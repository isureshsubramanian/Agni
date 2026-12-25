namespace Agni.Runtime;

internal sealed class WebRouteNode
{
    public Dictionary<string, WebRouteNode> Fixed { get; } = new(StringComparer.Ordinal);

    public WebRouteNode? Value { get; set; }

    public Dictionary<string, WebRoute> Routes { get; } = new(StringComparer.Ordinal);
}
