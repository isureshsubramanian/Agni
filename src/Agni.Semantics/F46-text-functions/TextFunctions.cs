using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public static class TextFunctions
{
    public static FunctionSymbol Find { get; } = Method("find", BuiltInTypes.OptionOf(AgniType.IntType), "part");

    public static FunctionSymbol Split { get; } = Method("split", CollectionTypes.ListOf(AgniType.Text), "separator");

    public static FunctionSymbol Lines { get; } = Method("lines", CollectionTypes.ListOf(AgniType.Text));

    public static FunctionSymbol Trim { get; } = Method("trim", AgniType.Text);

    public static FunctionSymbol Replace { get; } = Method("replace", AgniType.Text, "part", "replacement");

    public static FunctionSymbol ToUpper { get; } = Method("to_upper", AgniType.Text);

    public static FunctionSymbol ToLower { get; } = Method("to_lower", AgniType.Text);

    public static FunctionSymbol ToInt { get; } = Method("to_int", BuiltInTypes.ResultOf(AgniType.IntType, AgniType.Text));

    public static FunctionSymbol ToFloat { get; } = Method("to_float", BuiltInTypes.ResultOf(AgniType.FloatType, AgniType.Text));

    public static IReadOnlyList<FunctionSymbol> All { get; } = [Find, Split, Lines, Trim, Replace, ToUpper, ToLower, ToInt, ToFloat];

    public static string List => "'find(part)', 'split(separator)', 'lines()', 'trim()', 'replace(part, replacement)', 'to_upper()', 'to_lower()', 'to_int()' and 'to_float()'";

    public static bool LooksForText(Symbol? function) => ReferenceEquals(function, Split) || ReferenceEquals(function, Replace);

    private static FunctionSymbol Method(string name, AgniType result, params string[] parameters) => new(
        name,
        [.. parameters.Select(static p => new ParameterSymbol(p, AgniType.Text, ParameterMarker.None, null, default(TextSpan)))],
        result,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}

internal sealed partial class FileChecker
{
    private void CheckTextToFind(FunctionSymbol method, SyntaxNode[] arguments)
    {
        if (TextFunctions.LooksForText(method) && arguments is [{ } first, ..] && WrittenText(first) is { Token.TextValue.Length: 0 } empty)
        {
            Report(
                DiagnosticCodes.EmptyTextToFind,
                empty.Span,
                $"'.{method.Name}()' looks for an empty text here, so this line would always stop the program. Write the text to look for.");
        }
    }

    private (SyntaxToken Name, string Guard)? EmptyLookGuard(SyntaxNode call, List<SyntaxNode> guards)
    {
        if (call.Kind != SyntaxKind.CallExpression || !_symbols.TryGetValue(call, out Symbol? symbol) || !TextFunctions.LooksForText(symbol)
            || !new CallSyntax(call).Arguments.Any() || WrittenText(new CallSyntax(call).Arguments.First().Value) is not null)
        {
            return null;
        }

        SyntaxNode sought = TreeReader.Unwrap(new CallSyntax(call).Arguments.First().Value);
        bool guarded = guards.Any(g => g.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(g) is var b && b.Operator.Kind == TokenKind.BangEqual
            && ((SameRuleValue(sought, b.Left) && IsWrittenEmpty(b.Right)) || (SameRuleValue(sought, b.Right) && IsWrittenEmpty(b.Left))));
        return guarded ? null : (new FieldAccessSyntax(new CallSyntax(call).Callee).Name, sought.Kind == SyntaxKind.NameExpression ? Formatter.OneLine(_tree, sought) + " != \"\"" : "");
    }

    private static bool IsWrittenEmpty(SyntaxNode node) => WrittenText(node) is { Token.TextValue.Length: 0 };

    private static SyntaxToken? WrittenText(SyntaxNode argument)
    {
        SyntaxNode value = argument.Kind == SyntaxKind.Argument && TreeReader.FirstExpression(argument) is { } inner ? inner : argument;
        value = TreeReader.Unwrap(value);
        return value.Kind == SyntaxKind.LiteralExpression ? value.ChildToken(TokenKind.TextLiteral) : null;
    }
}
