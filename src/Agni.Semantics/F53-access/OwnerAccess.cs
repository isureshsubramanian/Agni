namespace Agni.Semantics;

public sealed record OwnerAccess(bool Public, bool SignedIn, IReadOnlyList<string> Roles, IReadOnlyList<string> Keys);
