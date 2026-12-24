using Agni.Diagnostics;

namespace Agni.Semantics;

public static class DatabaseFunctions
{
    public static FunctionSymbol Open { get; } = Make(DatabaseTypes.OpenName, BuiltInTypes.ResultOf(AgniType.Database, BuiltInTypes.DatabaseError), waits: true);

    public static FunctionSymbol Read { get; } = Make("read", AgniType.Error, waits: true);

    public static FunctionSymbol ReadOne { get; } = Make("read_one", AgniType.Error, waits: true);

    public static FunctionSymbol Change { get; } = Make("change", BuiltInTypes.ResultOf(AgniType.IntType, BuiltInTypes.DatabaseError), waits: true);

    public static FunctionSymbol ChangeRead { get; } = Make("change_read", AgniType.Error, waits: true);

    public static FunctionSymbol ChangeMany { get; } = Make("change_many", BuiltInTypes.ResultOf(AgniType.IntType, BuiltInTypes.DatabaseError), waits: true);

    public static FunctionSymbol ForUser { get; } = Make("for_user", AgniType.Database, waits: false, ("name", AgniType.Text));

    public static FunctionSymbol WithLimit { get; } = Make("with_limit", AgniType.Database, waits: false, ("seconds", AgniType.IntType));

    public static IReadOnlyList<FunctionSymbol> Methods { get; } = [Read, ReadOne, Change, ChangeRead, ChangeMany, ForUser, WithLimit];

    public static string List => "'read', 'read_one', 'change', 'change_read', 'change_many', 'for_user(name)' and 'with_limit(seconds)'";

    public static FunctionSymbol? FindMethod(string name) => Methods.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    public static bool Contains(Symbol? function) => ReferenceEquals(function, Open) || Methods.Any(m => ReferenceEquals(m, function));

    public static DatabaseCallKind KindOf(FunctionSymbol function) =>
        ReferenceEquals(function, Open) ? DatabaseCallKind.Open
        : ReferenceEquals(function, Read) ? DatabaseCallKind.Read
        : ReferenceEquals(function, ReadOne) ? DatabaseCallKind.ReadOne
        : ReferenceEquals(function, Change) ? DatabaseCallKind.Change
        : ReferenceEquals(function, ChangeRead) ? DatabaseCallKind.ChangeRead
        : ReferenceEquals(function, ChangeMany) ? DatabaseCallKind.ChangeMany
        : ReferenceEquals(function, ForUser) ? DatabaseCallKind.ForUser
        : ReferenceEquals(function, WithLimit) ? DatabaseCallKind.WithLimit
        : throw new ArgumentOutOfRangeException(nameof(function), "This is not a database function.");

    private static FunctionSymbol Make(string name, AgniType result, bool waits, params (string Name, AgniType Type)[] parameters) => new(
        name,
        [.. parameters.Select(static p => new ParameterSymbol(p.Name, p.Type, ParameterMarker.None, null, default(TextSpan)))],
        result,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true)
    {
        IsAsync = waits,
    };
}
