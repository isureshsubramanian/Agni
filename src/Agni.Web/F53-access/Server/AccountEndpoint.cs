namespace Agni.Web.Access;

internal sealed record AccountEndpoint(string Method, string Address, AccessRule Access, bool Fresh, IReadOnlyList<string> Fields,
    Func<AccountCall, Task<WebAnswer>> Answer);
