using Agni.Diagnostics;

namespace Agni.Semantics;

public static class NamedProperties
{
    public const string IsSortedName = "is_sorted";

    public const string SameItemsName = "same_items";

    public const string OrderedItems = "Int, Byte, Float or Text (texts by character code, as compare_text orders them), or a range type of one of these";

    public const string FloatOrderReading = "contains no NaN and each item is less than or equal to the next";

    public static FunctionSymbol IsSorted { get; } = Property(IsSortedName, ["values"], TypeParameterLimit.Ordered);

    public static FunctionSymbol SameItems { get; } = Property(SameItemsName, ["first", "second"], TypeParameterLimit.Equal);

    public static IReadOnlyList<FunctionSymbol> All { get; } = [IsSorted, SameItems];

    public static bool IsProperty(FunctionSymbol? function) =>
        function is not null && All.Any(p => ReferenceEquals(p, function));

    public static AgniType Unranged(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        AgniType current = type;
        while (current.Kind == TypeKind.Range && current.Base is { } plain)
        {
            current = plain;
        }

        return current;
    }

    public static bool IsOrdered(AgniType item) =>
        Unranged(item).Kind is TypeKind.IntType or TypeKind.Byte or TypeKind.FloatType or TypeKind.Text;

    private static FunctionSymbol Property(string name, IReadOnlyList<string> parameters, TypeParameterLimit limit)
    {
        AgniType item = AgniType.ForTypeParameter("T", 0, limit);
        return new(
            name,
            [.. parameters.Select(p => new ParameterSymbol(p, CollectionTypes.ListOf(item), ParameterMarker.None, null, default(TextSpan)))],
            AgniType.Bool,
            isPublic: true,
            declaration: null,
            nameSpan: default,
            isBuiltIn: true)
        {
            TypeParameters = [item],
        };
    }
}
