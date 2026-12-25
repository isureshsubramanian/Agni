namespace Agni.Web;

public sealed record PersonSession(string User, IReadOnlyList<string> Roles, DateTimeOffset Made, DateTimeOffset Proof, bool Device);
