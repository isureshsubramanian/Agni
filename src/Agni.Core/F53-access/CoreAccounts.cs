namespace Agni.Core;

public sealed record CoreAccounts(string Manager, IReadOnlyList<string> Roles, bool OpenSignUp, string? MessageFunction);
