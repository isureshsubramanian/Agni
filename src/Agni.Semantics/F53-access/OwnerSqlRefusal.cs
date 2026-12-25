namespace Agni.Semantics;

internal sealed class OwnerSqlRefusal(string message, string code = "AGNI3860") : Exception(message)
{
    public string Code { get; } = code;
}
