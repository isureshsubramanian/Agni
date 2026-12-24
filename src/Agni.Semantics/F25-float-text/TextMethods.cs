using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public static class TextMethods
{
    public const string LengthName = "length";

    public static FunctionSymbol Contains { get; } = Method("contains", "part");

    public static FunctionSymbol StartsWith { get; } = Method("starts_with", "prefix");

    public static FunctionSymbol EndsWith { get; } = Method("ends_with", "suffix");

    public static IReadOnlyList<FunctionSymbol> All { get; } = [Contains, StartsWith, EndsWith, .. TextFunctions.All];

    public static string List => "'length', 'contains(part)', 'starts_with(prefix)', 'ends_with(suffix)', " + TextFunctions.List + ", and a part is read with 't[a..b]' or 't[i]'";

    public static FunctionSymbol? Find(string name) =>
        All.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    public static bool IsName(string name) => Find(name) is not null || string.Equals(name, LengthName, StringComparison.Ordinal);

    public static bool IsText(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is not null)
        {
            plain = plain.Base;
        }

        return plain.Kind == TypeKind.Text;
    }

    private static FunctionSymbol Method(string name, string parameter) => new(
        name,
        [new ParameterSymbol(parameter, AgniType.Text, ParameterMarker.None, null, default(TextSpan))],
        AgniType.Bool,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}

internal sealed partial class FileChecker
{
    private AgniType CheckTextField(SyntaxToken nameToken)
    {
        string name = TextOf(nameToken);
        if (string.Equals(name, TextMethods.LengthName, StringComparison.Ordinal))
        {
            return AgniType.IntType;
        }

        string message = TextMethods.Find(name) is not null
            ? $"'{name}' is a function of a Text; call it with brackets: '.{name}(...)'."
            : $"A Text has nothing named '{name}'. It has {TextMethods.List}.";
        Report(DiagnosticCodes.UnknownField, nameToken.Span, message);
        return AgniType.Error;
    }

    private AgniType CheckTextCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments)
    {
        string name = TextOf(nameToken);
        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        if (string.Equals(name, TextMethods.LengthName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.NotAFunction,
                argumentList?.Span ?? nameToken.Span,
                $"'length' is the number of characters, read without brackets: '{TextOf(receiver)}.length'.",
                fixes: argumentList is null ? null : [new SuggestedFix("Remove the brackets", [new TextEdit(Location(argumentList.Span), string.Empty)], isMachineSafe: arguments.Length == 0)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        FunctionSymbol method = TextMethods.Find(name)!;
        _symbols[call] = method;
        _symbols[callee] = method;
        CheckArguments(call, method, arguments, argumentList);
        CheckTextToFind(method, arguments);
        return method.ReturnType;
    }

}
