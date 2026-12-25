using Agni.Diagnostics;

namespace Agni.Semantics;

public static class WebValueFunctions
{
    public const string FromName = "from";

    public static FunctionSymbol Now { get; } = Make("now", [], WebValueTypes.Moment);

    public static FunctionSymbol SameSecret { get; } = Make("same_secret", [("a", WebValueTypes.Secret), ("b", WebValueTypes.Secret)], AgniType.Bool);

    public static FunctionSymbol TestSecret { get; } = Make("test_secret", [("text", AgniType.Text)], WebValueTypes.Secret);

    public static IReadOnlyList<FunctionSymbol> Functions { get; } = [Now, SameSecret, TestSecret];

    private static readonly Dictionary<AgniType, FunctionSymbol> Conversions = MakeConversions();

    public static FunctionSymbol ConversionTo(AgniType type) => Conversions[type];

    public static AgniType? ConvertedType(Symbol? symbol)
    {
        foreach ((AgniType type, FunctionSymbol conversion) in Conversions)
        {
            if (ReferenceEquals(conversion, symbol))
            {
                return type;
            }
        }

        return null;
    }

    public static bool GivesWayToOwnNames(Symbol? symbol) =>
        IsWebValueFunction(symbol) || SettingsFunctions.Contains(symbol as FunctionSymbol) || WebLogNames.IsLog(symbol);

    public static bool IsWebValueFunction(Symbol? symbol) =>
        symbol is FunctionSymbol function && (Functions.Contains(function) || ConvertedType(function) is not null);

    private static Dictionary<AgniType, FunctionSymbol> MakeConversions()
    {
        var conversions = new Dictionary<AgniType, FunctionSymbol>(ReferenceEqualityComparer.Instance);
        foreach (AgniType type in WebValueTypes.CheckedTexts)
        {
            conversions.Add(type, Make(FromName, [("text", AgniType.Text)], BuiltInTypes.ResultOf(type, AgniType.Text)));
        }

        return conversions;
    }

    private static FunctionSymbol Make(string name, (string Name, AgniType Type)[] parameters, AgniType result) => new(
        name,
        [.. parameters.Select(static p => new ParameterSymbol(p.Name, p.Type, ParameterMarker.None, null, default(TextSpan)))],
        result,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}
