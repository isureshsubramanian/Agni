using Agni.Diagnostics;

namespace Agni.Semantics;

public static class WebSiteNames
{
    public const string ServeName = "serve";

    public const string CreatedName = "Created";

    public const string BodyField = "body";

    public const string AtField = "at";

    public const string SettingsKey = "settings";

    public static FunctionSymbol Serve { get; } = new(ServeName, [], AgniType.Nothing, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true)
    {
        IsAsync = true,
    };

    public static bool IsServe(Symbol? symbol) => ReferenceEquals(symbol, Serve);

    public static bool IsCreated(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == TypeKind.Record && type.Data is { Definition: { Declaration: null, Name: CreatedName } definition } && definition.TypeParameters.Count == 1;
    }
}
