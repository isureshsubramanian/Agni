using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string SecretKept = "Keep it a Secret: give it to a Secret parameter or field, or as a value of a sql\"...\" command, and compare two Secrets with 'same_secret(a, b)'.";

    private void DeclareWebValueFunctions()
    {
        foreach (FunctionSymbol function in WebValueFunctions.Functions)
        {
            if (_fileScope.Lookup(function.Name) is null)
            {
                _fileScope.TryDeclare(function);
            }
        }

        DeclareSettingsFunction();
        DeclareWebCallFunctions();
    }

    private bool IsOwnTypeName(string name) =>
        _dataTypes.ContainsKey(name) || _rangeTypes.ContainsKey(name) || _interfaces.ContainsKey(name) || _foreignObjectNames.ContainsKey(name)
        || _unsupportedTypeNames.Contains(name) || _clashedTypeNames.Contains(name) || DeclaredTypeNames().Contains(name);

    private AgniType? WebValueTypeNamed(string name) => IsOwnTypeName(name) ? null : WebValueTypes.Find(name);

    private bool? ExpectWebValue(AgniType expected, AgniType actual, SyntaxNode value, string context)
    {
        if (expected.IsError || actual.IsError)
        {
            return null;
        }

        if (expected.Kind != TypeKind.Secret && WebValueTypes.HoldsSecret(actual) && expected.Plain == AgniType.Text)
        {
            Report(
                DiagnosticCodes.SecretShown,
                value.Span,
                $"{context}, but this is {ShownType(actual)}. A Secret is never turned into Text. {SecretKept}");
            return false;
        }

        if (expected.Kind == TypeKind.CheckedText && actual.Plain == AgniType.Text)
        {
            return CheckWrittenWebValue(expected, actual, value, context);
        }

        return actual.Kind == TypeKind.CheckedText && expected == AgniType.Text ? true : null;
    }

    private bool CheckWrittenWebValue(AgniType expected, AgniType actual, SyntaxNode value, string context)
    {
        if (actual == AgniType.Text && WrittenText(value) is { } written)
        {
            string text = written.Token.TextValue ?? string.Empty;
            if (WebValueChecks.Problem(expected.Name, text) is not { } problem)
            {
                return true;
            }

            Report(
                DiagnosticCodes.CheckedValueWritten,
                value.Span,
                $"The text {DataText.Quote(text)} is not {WithArticle(expected)}: {problem}. Write {WebValueChecks.Wanted(expected.Name)}.");
            return false;
        }

        Report(
            DiagnosticCodes.CheckedValueUnchecked,
            value.Span,
            $"{context}, but this is {ShownType(actual)}, which is not checked yet. Check it with '{expected.Name}.{WebValueFunctions.FromName}(text)', which gives a Result, and handle the Err case; only a text written in the program is checked by the compiler.");
        return false;
    }

    private bool CompareWebValueWithText(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right, AgniType rightType)
    {
        (AgniType Checked, SyntaxNode Other, AgniType OtherType)? pair =
            leftType.Kind == TypeKind.CheckedText && rightType.Plain == AgniType.Text ? (leftType, right, rightType)
            : rightType.Kind == TypeKind.CheckedText && leftType.Plain == AgniType.Text ? (rightType, left, leftType)
            : null;
        if (pair is not { } found)
        {
            return false;
        }

        CheckWrittenWebValue(found.Checked, found.OtherType, found.Other, $"'{TextOf(op)}' compares {WithArticle(found.Checked)} with another {found.Checked}");
        return true;
    }

    private bool ReportSecretShown(SyntaxNode at, AgniType type, string how)
    {
        if (type.IsError || !WebValueTypes.HoldsSecret(type))
        {
            return false;
        }

        string what = type.Kind == TypeKind.Secret ? "A Secret" : $"{Capitalised(WithArticle(type))} holds a Secret, so it";
        Report(DiagnosticCodes.SecretShown, at.Span, $"{what} cannot be {how}, because the text of a Secret is never shown. {SecretKept}");
        return true;
    }

    private bool ReportSecretCompared(SyntaxToken op, AgniType left, AgniType right)
    {
        if (left.IsError || right.IsError || (!WebValueTypes.HoldsSecret(left) && !WebValueTypes.HoldsSecret(right)))
        {
            return false;
        }

        string fix = left.Kind == TypeKind.Secret || right.Kind == TypeKind.Secret
            ? "Use 'same_secret(a, b)', which takes the same time for every pair of Secrets."
            : "Compare the other fields one by one, and the Secrets with 'same_secret(a, b)', which takes the same time for every pair.";
        Report(
            DiagnosticCodes.SecretCompared,
            op.Span,
            $"'{TextOf(op)}' does not compare Secrets, because how long it takes would tell a guesser how much of a guess is right. {fix}");
        return true;
    }

    private bool ReportSecretKey(AgniType key, TextSpan at, string role)
    {
        if (key.IsError || !WebValueTypes.HoldsSecret(key))
        {
            return false;
        }

        Report(
            DiagnosticCodes.SecretAsKey,
            at,
            $"{(key.Kind == TypeKind.Secret ? "A Secret" : Capitalised(WithArticle(key)) + ", which holds a Secret,")} cannot be {role}: finding it would compare Secrets, and printing the collection would show them. Keep the Secret in a record field and use another value, such as an id, as the {(role.Contains("key", StringComparison.Ordinal) ? "key" : "item")}.");
        return true;
    }

    private bool ReportSecretInUnwrap(SyntaxToken nameToken, AgniType type)
    {
        if (type.Kind != TypeKind.Result || type.Failure is not { } failure || failure.IsError || !WebValueTypes.HoldsSecret(failure))
        {
            return false;
        }

        Report(
            DiagnosticCodes.SecretInUnwrap,
            nameToken.Span,
            $"'.unwrap()' shows the Err value in its stop message, and the Err value of {type} holds a Secret. Handle the Err case with 'match' or pass it on with '?'.");
        return true;
    }

    private AgniType? CheckWebValueConversion(SyntaxNode call, SyntaxNode receiver, SyntaxNode[] arguments, SyntaxToken nameToken)
    {
        if (TreeReader.Unwrap(receiver) is not { Kind: SyntaxKind.NameExpression } named
            || named.ChildTokens().FirstOrDefault() is not { Kind: TokenKind.TypeName } typeToken
            || _scope.Lookup(TextOf(typeToken)) is not null
            || WebValueTypeNamed(TextOf(typeToken)) is not { } type)
        {
            return null;
        }

        string name = TextOf(nameToken);
        if (type.Kind == TypeKind.Secret)
        {
            Report(
                DiagnosticCodes.SecretShown,
                nameToken.Span,
                $"A Secret has no '{WebValueTypes.SecretName}.{name}': a Secret is never made from or turned into Text in the program. It arrives from outside, as JSON or a database row; a test makes one with 'test_secret(\"...\")'.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (!string.Equals(name, WebValueFunctions.FromName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.RangeTypeFunctionUnknown,
                nameToken.Span,
                $"The type '{type}' has one function of its own, the checked conversion '{type}.{WebValueFunctions.FromName}(...)'; it has no '{name}'.",
                fixes: [new SuggestedFix($"Use '{WebValueFunctions.FromName}'", [new TextEdit(Location(nameToken.Span), WebValueFunctions.FromName)], isMachineSafe: false)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (arguments.Length != 1 || TreeReader.FirstExpression(arguments[0]) is not { } value)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'{type}.{WebValueFunctions.FromName}' takes 1 argument, the Text to check, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        AgniType given = CheckValue(value, AgniType.Text);
        if (!ExpectType(AgniType.Text, given, value, $"'{type}.{WebValueFunctions.FromName}' checks a Text"))
        {
            return AgniType.Error;
        }

        _symbols[call] = WebValueFunctions.ConversionTo(type);
        return BuiltInTypes.ResultOf(type, AgniType.Text);
    }

    private static string? WebValueDatabaseName(AgniType type) => type.Kind switch
    {
        TypeKind.Secret => AgniType.Text.Name,
        TypeKind.CheckedText when WebValueTypes.IsDayOrMoment(type) => type.Name,
        TypeKind.CheckedText => AgniType.Text.Name,
        _ => null,
    };

    private void CheckWebValueRules()
    {
        CheckTestSecretPlaces();
        CheckSettingsPlaces();
        CheckSecretTypeArguments();
        CheckSecretsGivenToDotnet();
        CheckWebCallRules();
        CheckPagePlaces();
        CheckWebTestPlaces();
        CheckAccountValuePlaces();
    }

    private void CheckTestSecretPlaces()
    {
        SyntaxNode[] calls = [.. _tree.Root.DescendantNodesAndSelf()
            .Where(n => n.Kind == SyntaxKind.CallExpression && ReferenceEquals(_symbols.GetValueOrDefault(n), WebValueFunctions.TestSecret))];
        if (calls.Length == 0)
        {
            return;
        }

        FunctionSymbol[] functions = [.. _functions.Concat(_dataTypes.Values.SelectMany(static d => d.Members).Select(static m => m.Function))];
        HashSet<FunctionSymbol> reached = ReachedFromOutside(functions);
        var allowed = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode place in _tests.Select(static t => t.Declaration).OfType<SyntaxNode>()
            .Concat(functions.Where(f => !reached.Contains(f)).Select(static f => f.Declaration).OfType<SyntaxNode>()))
        {
            allowed.UnionWith(place.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression));
        }

        foreach (SyntaxNode call in calls.Where(c => !allowed.Contains(c)))
        {
            Report(
                DiagnosticCodes.TestSecretOutsideTests,
                new CallSyntax(call).Callee.Span,
                "'test_secret' makes a Secret from written text, which only a test may do. Use it in a 'test' block, or in a function that 'main' and the public functions never reach.");
        }
    }

    private HashSet<FunctionSymbol> ReachedFromOutside(FunctionSymbol[] functions, IEnumerable<FunctionSymbol>? also = null)
    {
        var reached = new HashSet<FunctionSymbol>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<FunctionSymbol>(functions.Where(static f => f.IsPublic || string.Equals(f.Name, MainName, StringComparison.Ordinal)).Concat(also ?? []));
        while (waiting.Count > 0)
        {
            FunctionSymbol function = waiting.Pop();
            if (!reached.Add(function) || function.Declaration is not { } declaration)
            {
                continue;
            }

            foreach (FunctionSymbol used in declaration.DescendantNodesAndSelf().Select(n => _symbols.GetValueOrDefault(n)).OfType<FunctionSymbol>())
            {
                IEnumerable<FunctionSymbol> targets = used.InterfaceOwner is not null || used.Declaration is null
                    ? functions.Where(f => string.Equals(f.Name, used.Name, StringComparison.Ordinal))
                    : [used];
                foreach (FunctionSymbol target in targets.Where(t => !reached.Contains(t)))
                {
                    waiting.Push(target);
                }
            }
        }

        return reached;
    }

    private void CheckSecretTypeArguments()
    {
        foreach ((SyntaxNode site, IReadOnlyList<AgniType> arguments) in _typeArguments)
        {
            if (_symbols.GetValueOrDefault(site) is FunctionSymbol function && arguments.Any(WebValueTypes.HoldsSecret))
            {
                ReportSecretInGeneric(site.Kind == SyntaxKind.CallExpression ? new CallSyntax(site).Callee.Span : site.Span, $"'{function.Name}'");
            }
        }

        var reported = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        foreach ((SyntaxNode node, AgniType type) in _types.OrderBy(static pair => pair.Key.Span.Start))
        {
            if (type.Data is { IsBuiltIn: false, Arguments.Count: > 0 } data && data.Arguments.Any(WebValueTypes.HoldsSecret) && reported.Add(type))
            {
                ReportSecretInGeneric(node.Span, $"'{data.Definition.Name}'");
            }
        }
    }

    private bool ReportSecretBehindInterface(SyntaxNode at, AgniType given, AgniType wanted)
    {
        if (!WebValueTypes.HoldsSecret(given))
        {
            return false;
        }

        Report(
            DiagnosticCodes.SecretInGeneric,
            at.Span,
            $"{Capitalised(WithArticle(given))} holds a Secret, so it cannot be used as {WithArticle(wanted)}: code that takes any {wanted} may print it with all its fields. Use the record by its own type, or keep the Secret outside the record and pass it on its own.");
        return true;
    }

    private void ReportSecretInGeneric(TextSpan at, string generic) =>
        Report(
            DiagnosticCodes.SecretInGeneric,
            at,
            $"A Secret cannot be given to the type parameter of {generic}: code written for any type may print or compare its values. Write a function or record that takes the Secret by its own type.");

    private void CheckSecretsGivenToDotnet()
    {
        foreach (SyntaxNode block in _tree.Root.ChildNodes().Where(static n => n.Kind == SyntaxKind.ForeignDeclaration))
        {
            foreach (SyntaxNode parameter in block.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.Parameter))
            {
                if (_symbols.GetValueOrDefault(parameter) is ParameterSymbol { } symbol && !symbol.Type.IsError && WebValueTypes.HoldsSecret(symbol.Type))
                {
                    ReportSecretShown(parameter, symbol.Type, "given to a .NET method");
                }
            }
        }
    }
}
