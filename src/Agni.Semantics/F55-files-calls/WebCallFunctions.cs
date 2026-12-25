using Agni.Diagnostics;

namespace Agni.Semantics;

public static class WebCallFunctions
{
    public const string BearerLabel = "bearer";

    public static FunctionSymbol Get { get; } = Make("web_get");

    public static FunctionSymbol Post { get; } = Make("web_post");

    public static FunctionSymbol Put { get; } = Make("web_put");

    public static FunctionSymbol Delete { get; } = Make("web_delete");

    public static IReadOnlyList<FunctionSymbol> All { get; } = [Get, Post, Put, Delete];

    public static bool Contains(Symbol? function) => function is FunctionSymbol found && All.Any(f => ReferenceEquals(f, found));

    public static bool IsName(string name) => All.Any(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    public static string MethodOf(FunctionSymbol function) =>
        ReferenceEquals(function, Get) ? "get"
        : ReferenceEquals(function, Post) ? "post"
        : ReferenceEquals(function, Put) ? "put"
        : ReferenceEquals(function, Delete) ? "delete"
        : throw new ArgumentOutOfRangeException(nameof(function), "This is not a web call.");

    public static bool TakesBody(string method) => method is "post" or "put";

    private static FunctionSymbol Make(string name) =>
        new(name, [], AgniType.Error, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true)
        {
            IsAsync = true,
        };
}
