namespace Agni.Web;

public sealed record AccessRule(
    bool Public = false,
    bool SignedIn = false,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? Keys = null);
