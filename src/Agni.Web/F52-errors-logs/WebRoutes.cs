using System.Collections.Frozen;

namespace Agni.Web;

public sealed class WebRoutes(IEnumerable<string> routePatterns)
{
    public const string Unmatched = "(unmatched)";

    private readonly FrozenSet<string> patterns = routePatterns.ToFrozenSet(StringComparer.Ordinal);

    public string Resolve(string? matchedRoutePattern) =>
        matchedRoutePattern is not null && patterns.TryGetValue(matchedRoutePattern, out string? pattern)
            ? pattern
            : Unmatched;
}
