namespace Agni.Semantics;

public static partial class BuiltIns
{
    public static FunctionSymbol OrErr { get; } = new(
        "or_err",
        [new ParameterSymbol("problem", AgniType.Error, ParameterMarker.None, null, default)],
        AgniType.Error,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}
