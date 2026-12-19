using Agni.Diagnostics;

namespace Agni.Semantics;

public static class NamedProperties
{
    public const string IsSortedName = "is_sorted";

    public const string SameItemsName = "same_items";

    public static FunctionSymbol IsSorted { get; } = Property(IsSortedName, ["values"]);

    public static FunctionSymbol SameItems { get; } = Property(SameItemsName, ["first", "second"]);

    public static IReadOnlyList<FunctionSymbol> All { get; } = [IsSorted, SameItems];

    public static bool IsProperty(FunctionSymbol? function) =>
        function is not null && All.Any(p => ReferenceEquals(p, function));

    private static FunctionSymbol Property(string name, IReadOnlyList<string> parameters) => new(
        name,
        [.. parameters.Select(p => new ParameterSymbol(p, CollectionTypes.ListOf(AgniType.IntType), ParameterMarker.None, null, default(TextSpan)))],
        AgniType.Bool,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}
