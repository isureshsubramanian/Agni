namespace Agni.Semantics;

public static class DatabaseFunctions
{
    public static FunctionSymbol Open { get; } = new(
        DatabaseTypes.OpenName,
        [],
        BuiltInTypes.ResultOf(AgniType.Database, BuiltInTypes.DatabaseError),
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true)
    {
        IsAsync = true,
    };
}
