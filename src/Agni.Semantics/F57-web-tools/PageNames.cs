using Agni.Diagnostics;

namespace Agni.Semantics;

public static class PageNames
{
    public const string RequestName = "PageRequest";

    public const string PageName = "Page";

    public const string AfterField = "after";

    public const string RowsField = "rows";

    public const string FetchField = "fetch";

    public const string ItemsField = "items";

    public const string NextField = "next";

    public const string CutName = "cut";

    public const string InputKey = "page";

    public static IReadOnlyList<string> QueryKeys { get; } = [AfterField, RowsField];

    private static readonly AgniType Item = AgniType.ForTypeParameter("T", 0);

    public static FunctionSymbol Cut { get; } = new(
        CutName,
        [
            new ParameterSymbol("rows", CollectionTypes.ListOf(Item), ParameterMarker.None, null, default(TextSpan)),
            new ParameterSymbol("key", CollectionTypes.FunctionOf([Item], AgniType.IntType), ParameterMarker.None, null, default(TextSpan)),
        ],
        Item,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true)
    {
        TypeParameters = [Item],
    };

    public static bool IsRequest(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == TypeKind.Record && type.Data is { Definition: { Declaration: null, Name: RequestName } definition } && definition.TypeParameters.Count == 0;
    }

    public static bool IsPage(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == TypeKind.Record && type.Data is { Definition: { Declaration: null, Name: PageName } definition } && definition.TypeParameters.Count == 1;
    }

    public static AgniType? ItemOf(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IsPage(type) && type.Data!.Arguments.Count == 1 ? type.Data.Arguments[0] : null;
    }
}
