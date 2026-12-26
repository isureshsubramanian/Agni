using Agni.Diagnostics;

namespace Agni.Semantics;

public static class WebTestFunctions
{
    public const string RolesLabel = "roles";

    public const string KeysLabel = "keys";

    public const string FreshLabel = "fresh";

    public const string DeviceLabel = "device";

    public const string BodyLabel = "body";

    public const string AccountAddress = "/account/";

    public static FunctionSymbol Server { get; } = Make("test_server", BuiltInTypes.TestServer, isAsync: true);

    public static FunctionSymbol Visitor { get; } = Make("visitor", BuiltInTypes.TestVisitor);

    public static FunctionSymbol Stranger { get; } = Make("stranger", BuiltInTypes.TestVisitor);

    public static FunctionSymbol Program { get; } = Make("program", BuiltInTypes.TestVisitor);

    public static FunctionSymbol Pretend { get; } = Make("pretend", AgniType.Nothing);

    public static FunctionSymbol Send { get; } = Make("send", BuiltInTypes.TestAnswer, isAsync: true);

    public static FunctionSymbol SendText { get; } = Make("send_text", BuiltInTypes.TestAnswer, isAsync: true);

    public static FunctionSymbol Read { get; } = Make("read", AgniType.Error);

    public static FunctionSymbol Problem { get; } = Make("problem", BuiltInTypes.ResultOf(BuiltInTypes.TestProblem, BuiltInTypes.JsonError));

    public static FunctionSymbol Header { get; } = Make("header", BuiltInTypes.OptionOf(AgniType.Text));

    private static IReadOnlyList<FunctionSymbol> All { get; } = [Server, Visitor, Stranger, Program, Pretend, Send, SendText, Read, Problem, Header];

    public static bool IsServer(Symbol? symbol) => ReferenceEquals(symbol, Server);

    public static bool Contains(Symbol? symbol) => symbol is FunctionSymbol found && All.Any(function => ReferenceEquals(function, found));

    private static FunctionSymbol Make(string name, AgniType gives, bool isAsync = false) =>
        new(name, [], gives, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true) { IsAsync = isAsync };
}
