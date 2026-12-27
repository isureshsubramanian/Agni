using Agni.CheckedText;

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

    public static IReadOnlyList<FunctionSymbol> Methods => Library?.Functions ?? [];

    public static string List
    {
        get
        {
            string[] names = [.. Methods.Select(static m => $"'{m.Name}{(m.Parameters.Count == 0 ? string.Empty : "(" + string.Join(", ", m.Parameters.Select(static p => p.Name)) + ")")}'")];
            return names.Length < 2 ? string.Concat(names) : string.Join(", ", names[..^1]) + " and " + names[^1];
        }
    }

    private static HandleLibrary? Library => HandleLibrary.Find(HandleLibrary.DatabasePackage);

    public static FunctionSymbol? FindMethod(string name) => Methods.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    public static bool Contains(Symbol? function) => ReferenceEquals(function, Open) || HandleLibrary.IsHandleFunction(function);

    public static HandleCallKind KindOf(FunctionSymbol function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return ReferenceEquals(function, Open) ? HandleCallKind.Open : Library!.DeclarationOf(function) switch
        {
            { Answer: HandleAnswer.Rows, Changes: false } => HandleCallKind.Read,
            { Answer: HandleAnswer.Rows } => HandleCallKind.ChangeRead,
            { Answer: HandleAnswer.Row } => HandleCallKind.ReadOne,
            { Answer: HandleAnswer.Count, Many: true } => HandleCallKind.ChangeMany,
            { Answer: HandleAnswer.Count } => HandleCallKind.Change,
            { Name: "for_user" } => HandleCallKind.ForUser,
            { Name: "with_limit" } => HandleCallKind.WithLimit,
            _ => throw new ArgumentOutOfRangeException(nameof(function), "This is not a database function."),
        };
    }
}
