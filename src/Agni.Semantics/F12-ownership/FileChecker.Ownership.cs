using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private SyntaxNode? _markedMutCall;

    private SyntaxNode? _statementCall;

    private bool IsChangeable(Symbol symbol) =>
        !IsBlockHandle(symbol)
        && (symbol.IsAssignable
            || IsVisitedKeeper(symbol)
            || (symbol.Kind == SymbolKind.Field && _body?.Owner is not null && TreeReader.Has(_body.Declaration, TokenKind.MutKeyword)));

    private void ReportMutFunctionOutsideRecord(SyntaxToken mutKeyword)
    {
        TextSpan removal = RemovalOf(mutKeyword);
        Report(
            DiagnosticCodes.MutFunctionOutsideRecord,
            mutKeyword.Span,
            "'mut fn' is a record's own function that changes the record's fields, and this function is not inside a record. Remove 'mut' from the declaration. To change a value the function is given, mark that parameter 'mut' in the declaration and at each call.",
            fixes: [new SuggestedFix("Remove 'mut'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: true)]);
    }

    private void ReportMutFunctionGivingValue(SyntaxNode? returnTypeNode, AgniType returnType)
    {
        if (returnTypeNode is null || returnType.Kind is TypeKind.Nothing or TypeKind.Error || _broken.Contains(returnTypeNode))
        {
            return;
        }

        Report(
            DiagnosticCodes.NotYetSupported,
            returnTypeNode.Span,
            "A 'mut fn' that also gives back a value is not yet supported. Split it into a 'mut fn' that makes the change and a separate 'fn' that reads the value. Call them in that order.");
    }

    private void ReportFrozenWithoutEffect(SyntaxToken frozen, SyntaxNode operand, AgniType type)
    {
        if (type.IsError)
        {
            return;
        }

        SyntaxNode inner = TreeReader.Unwrap(operand);
        string? why = inner.Kind switch
        {
            SyntaxKind.LiteralExpression or SyntaxKind.TextExpression => $"'{TextOf(inner)}' is written here, so nothing else holds it or could change it.",
            SyntaxKind.UnaryExpression when inner.ChildTokens().FirstOrDefault() is { Kind: TokenKind.FrozenKeyword } => "the value is already 'frozen'.",
            SyntaxKind.UnaryExpression when inner.ChildTokens().FirstOrDefault() is { Kind: TokenKind.Minus }
                && TreeReader.FirstExpression(inner) is { Kind: SyntaxKind.LiteralExpression } => $"'{TextOf(inner)}' is written here, so nothing else holds it or could change it.",
            SyntaxKind.NameExpression when _symbols.TryGetValue(inner, out Symbol? written) && written.Kind == SymbolKind.Case && written.Name == "None"
                => "'None' is written here, so nothing else holds it or could change it.",
            _ when PlaceSymbol(inner) is { Kind: SymbolKind.LetValue } value => $"'{value.Name}' is a 'let' value, which can never change anyway.",
            _ when PlaceSymbol(inner) is ParameterSymbol { Marker: ParameterMarker.None } parameter => $"'{parameter.Name}' is a parameter without 'mut' or 'owned', which can never change anyway.",
            _ when PlaceSymbol(inner) is { Kind: SymbolKind.LoopValue } item => $"'{item.Name}' is a 'for' loop's value, which can never change anyway.",
            _ => null,
        };
        if (why is null)
        {
            return;
        }

        Report(
            DiagnosticCodes.FrozenWithoutEffect,
            frozen.Span,
            $"'frozen' has no effect here: {why} Remove 'frozen'.",
            fixes: [new SuggestedFix("Remove 'frozen'", [new TextEdit(Location(RemovalOf(frozen)), string.Empty)], isMachineSafe: true)]);
        if (PlaceSymbol(inner) is { Kind: SymbolKind.LetValue } letValue)
        {
            _frozenOnLets.Add((_diagnostics[^1], letValue));
        }
    }

    private TextSpan RemovalOf(SyntaxToken token)
    {
        int end = token.Span.End;
        string text = _file.Text;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return TextSpan.FromBounds(token.Span.Start, end);
    }

    private void CheckMutCallStatement(SyntaxNode statement)
    {
        SyntaxToken mutKeyword = statement.ChildTokens().First();
        SyntaxNode? expression = TreeReader.FirstExpression(statement);
        if (expression is null || _broken.Contains(statement) || TreeReader.IsAlreadyReported(expression))
        {
            if (expression is not null && !TreeReader.IsAlreadyReported(expression))
            {
                CheckExpression(expression);
            }

            return;
        }

        SyntaxNode inner = TreeReader.Unwrap(expression);
        bool isMethodCall = inner.Kind == SyntaxKind.CallExpression && inner.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression };
        bool isOwnCall = inner.Kind == SyntaxKind.CallExpression && inner.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression };
        SyntaxNode? outerMarked = _markedMutCall;
        _markedMutCall = isMethodCall || isOwnCall ? inner : null;
        AgniType type = CheckExpression(expression);
        _markedMutCall = outerMarked;
        if (type.IsError)
        {
            return;
        }

        if ((isMethodCall || isOwnCall) && _symbols.TryGetValue(inner, out Symbol? called) && called is FunctionSymbol { ChangesOwner: true })
        {
            return;
        }

        if (isMethodCall && _symbols.TryGetValue(inner, out Symbol? shouldBeMut) && shouldBeMut is FunctionSymbol shouldBe && _functionsThatShouldBeMut.Contains(shouldBe))
        {
            return;
        }

        string name = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? function) ? function.Name : TextOf(inner);
        string message = isMethodCall
            ? $"'{name}' does not change the value before the dot. 'mut' in front of a line is only for a record's 'mut fn'."
            : "'mut' in front of a line is only for calling a record's 'mut fn'. If a parameter is 'mut', mark the argument instead, as in 'add_line(mut order, line)'.";
        bool hasMarkedParameters = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? callee)
            && callee is FunctionSymbol { Parameters: var parameters } && parameters.Any(p => p.Marker != ParameterMarker.None);
        if (type.Kind != TypeKind.Nothing)
        {
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                mutKeyword.Span,
                message + " Replace the leading 'mut' with 'let _ =' to discard the result, or bind it to a name to use it.");
            return;
        }

        Report(
            DiagnosticCodes.MarkerDoesNotMatch,
            mutKeyword.Span,
            message + " Remove the leading 'mut'.",
            fixes: [new SuggestedFix("Remove 'mut'", [new TextEdit(Location(RemovalOf(mutKeyword)), string.Empty)], isMachineSafe: !hasMarkedParameters)]);
    }

    private bool InMutFunction => _body?.Owner is not null && TreeReader.Has(_body.Declaration, TokenKind.MutKeyword);

    private void CheckOwnMutCall(SyntaxNode call, FunctionSymbol function)
    {
        string name = function.Name;
        if (!InMutFunction)
        {
            Report(
                DiagnosticCodes.CannotChange,
                call.Span,
                _inlineFunctions.Count > 0
                    ? $"'{name}' is a 'mut fn' and changes the record, and an inline function never changes anything outside itself. Call '{name}' outside the inline function, from a 'mut fn' of the record."
                    : $"'{name}' is a 'mut fn' and changes the record, so only another 'mut fn' of the record can call it. Make this function a 'mut fn' too.",
                [Related(function, "the 'mut fn' is declared here")]);
            return;
        }

        if (ReferenceEquals(call, _markedMutCall))
        {
            return;
        }

        SuggestedFix[]? fixes = ReferenceEquals(call, _statementCall)
            ? [new SuggestedFix("Write 'mut' in front of the call", [new TextEdit(Location(new TextSpan(call.Span.Start, 0)), "mut ")], isMachineSafe: true)]
            : null;
        Report(
            DiagnosticCodes.MutMissingAtCall,
            call.Span,
            fixes is null
                ? $"'{name}' is a 'mut fn': it changes the record. Put the call on a line of its own: 'mut {TextOf(call)}'. Use a separate expression wherever a value is needed."
                : $"'{name}' is a 'mut fn': it changes the record, so the call says so: 'mut {TextOf(call)}'.",
            [Related(function, "the 'mut fn' is declared here")],
            fixes);
    }

    private void CheckMutMemberCall(SyntaxNode call, FunctionSymbol function)
    {
        if (!function.ChangesOwner || call.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.FieldAccessExpression } callee)
        {
            return;
        }

        SyntaxNode receiver = new FieldAccessSyntax(callee).Target;
        if (!ReferenceEquals(call, _markedMutCall))
        {
            ReportMutMissingOnMethod(call, receiver, function);
            return;
        }

        CheckChangeablePlace(receiver, $"'{function.Name}' changes the value before the dot");
    }

    private void ReportMutMissingOnMethod(SyntaxNode call, SyntaxNode receiver, FunctionSymbol function)
    {
        string receiverText = TextOf(receiver);
        SuggestedFix[]? fixes = null;
        bool changeable = IsChangeablePlace(receiver);
        if (ReferenceEquals(call, _statementCall) && changeable)
        {
            fixes =
            [
                new SuggestedFix(
                    "Write 'mut' in front of the call",
                    [new TextEdit(Location(new TextSpan(call.Span.Start, 0)), "mut ")],
                    isMachineSafe: true),
            ];
        }

        string what = function.IsBuiltIn ? $"'.{function.Name}()' changes '{receiverText}' in place" : $"'{function.Name}' is a 'mut fn': it changes '{receiverText}'";
        Report(
            DiagnosticCodes.MutMissingAtCall,
            call.Span,
            !changeable
                ? $"{what}. {MutPlaceAdvice("Call the method on that variable on a line of its own with 'mut' in front.")}"
                : fixes is null
                    ? $"{what}. Put the call on a line of its own: 'mut {TextOf(call)}'. Use a separate expression wherever a value is needed."
                    : $"{what}, so the call says so: 'mut {TextOf(call)}'.",
            function.IsBuiltIn ? null : [Related(function, "the 'mut fn' is declared here")],
            fixes);
    }

    private static ParameterMarker PassingMode(SyntaxToken? marker) => marker?.Kind switch
    {
        TokenKind.MutKeyword => ParameterMarker.Mut,
        TokenKind.OwnedKeyword => ParameterMarker.Owned,
        _ => ParameterMarker.None,
    };

    private void CheckArgumentMarker(SyntaxNode argumentNode, SyntaxNode value, AgniType type, ParameterSymbol parameter, FunctionSymbol function)
    {
        var argument = new ArgumentSyntax(argumentNode);
        SyntaxToken? marker = argument.Marker is { IsMissing: false } written ? written : null;
        ParameterMarker given = PassingMode(marker);
        if (given == parameter.Marker)
        {
            if (given == ParameterMarker.Mut && !type.IsError)
            {
                CheckChangeablePlace(value, $"'{function.Name}' changes its parameter '{parameter.Name}'");
            }
            else if (given == ParameterMarker.Owned && !type.IsError)
            {
                CheckOwnedArgument(value);
            }

            return;
        }

        IReadOnlyList<RelatedLocation>? declared = parameter.Declaration is null ? null : [Related(parameter, "the parameter is declared here")];
        if (parameter.Marker != ParameterMarker.None)
        {
            ReportRequiredArgumentMarker(value, parameter, function, marker, declared);
            return;
        }

        if (marker is null)
        {
            return;
        }

        string what = function.IsBuiltIn || function.Foreign is not null ? $"'{function.Name}'" : $"Parameter '{parameter.Name}' of '{function.Name}'";
        Report(
            DiagnosticCodes.MarkerDoesNotMatch,
            marker.Span,
            function.IsBuiltIn || function.Foreign is not null
                ? $"{what} neither changes nor takes over its arguments, so the call has no '{TextOf(marker)}'."
                : $"{what} is neither 'mut' nor 'owned', so the call has no '{TextOf(marker)}'.",
            declared,
            [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
    }

    private void ReportRequiredArgumentMarker(
        SyntaxNode value, ParameterSymbol parameter, FunctionSymbol function, SyntaxToken? marker,
        IReadOnlyList<RelatedLocation>? declared)
    {
        bool mut = parameter.Marker == ParameterMarker.Mut;
        string word = mut ? "mut" : "owned";
        DiagnosticCodeInfo code = marker is not null ? DiagnosticCodes.MarkerDoesNotMatch
            : mut ? DiagnosticCodes.MutMissingAtCall : DiagnosticCodes.OwnedMissingAtCall;
        TextSpan span = marker?.Span ?? value.Span;
        string prefix = mut
            ? $"'{function.Name}' changes its parameter '{parameter.Name}' in place"
            : $"'{function.Name}' takes over its parameter '{parameter.Name}'";
        if (mut && !IsChangeablePlace(value))
        {
            Report(code, span, $"{prefix}. {MutPlaceAdvice("Pass that variable with 'mut'.")}", declared);
            return;
        }

        if (!mut && UnsupportedHandOver(value) is { } source)
        {
            Report(code, span, $"{prefix}. To pass {source}, {OwnedCopyAdvice(value)}", declared);
            return;
        }

        string message = marker is null
            ? $"{prefix}, so the call says so: write '{word} {TextOf(value)}'."
            : $"Parameter '{parameter.Name}' of '{function.Name}' is '{word}', so the call writes '{word}', not '{TextOf(marker)}'.";
        if (!mut && TreeReader.Unwrap(value).Kind == SyntaxKind.NameExpression)
        {
            message += " Handing over the name ends its use here. If you still need the original, " + OwnedCopyAdvice(value);
        }
        else if (!mut && InParallelTask)
        {
            message += " If the task cannot read that value directly, " + OwnedCopyAdvice(value);
        }

        TextSpan edit = marker?.Span ?? new TextSpan(value.Span.Start, 0);
        string title = marker is null ? $"Write '{word}' in front of '{TextOf(value)}'" : $"Write '{word}'";
        Report(code, span, message, declared,
            [new SuggestedFix(title, [new TextEdit(Location(edit), marker is null ? word + " " : word)], isMachineSafe: true)]);
    }

    private static string MutPlaceAdvice(string next) =>
        $"Use a writable place, or store the value in a fresh 'var' first. {next}";

    private string OwnedCopyAdvice(SyntaxNode value)
    {
        string name = "handover";
        for (int suffix = 2; _scope.Lookup(name) is not null; suffix++)
        {
            name = "handover_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        string where = _visitFrames.Exists(frame => frame.InlineDepth == _inlineFunctions.Count)
            ? "inside the visit before the call"
            : InParallelTask
                ? "before the call in the item's block, or before 'parallel' if the item is just an expression"
                : "before the call";
        return $"copy it {where} with 'var {name} = {TextOf(value)}', then pass 'owned {name}'.";
    }

    private void RejectFieldMarker(ArgumentSyntax argument)
    {
        if (argument.Marker is not { IsMissing: false } marker)
        {
            return;
        }

        Report(
            DiagnosticCodes.MarkerDoesNotMatch,
            marker.Span,
            $"A field of a new value is given as it is; '{TextOf(marker)}' is only written for a parameter that is '{TextOf(marker)}'.",
            fixes: [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
    }

    private SyntaxNode? PlaceRoot(SyntaxNode value)
    {
        SyntaxNode node = TreeReader.Unwrap(value);
        while (node.Kind == SyntaxKind.FieldAccessExpression && TreeReader.FirstExpression(node) is { } target)
        {
            if (!_symbols.TryGetValue(node, out Symbol? field) || field is not FieldSymbol)
            {
                return null;
            }

            node = TreeReader.Unwrap(target);
        }

        return node.Kind == SyntaxKind.NameExpression ? node : null;
    }

    private Symbol? PlaceSymbol(SyntaxNode value) =>
        PlaceRoot(value) is { } root && _symbols.TryGetValue(root, out Symbol? symbol)
        && symbol.Kind is SymbolKind.Parameter or SymbolKind.LetValue or SymbolKind.VarVariable or SymbolKind.LoopValue or SymbolKind.Field
            ? symbol
            : null;

    private bool IsChangeablePlace(SyntaxNode value) =>
        GoesThroughKeeper(value) || (PlaceSymbol(value) is { } symbol && IsChangeable(symbol));

    private string? UnsupportedHandOver(SyntaxNode value)
    {
        SyntaxNode node = TreeReader.Unwrap(value);
        if (node.Kind == SyntaxKind.FieldAccessExpression && PlaceRoot(node) is not null)
        {
            return "a field";
        }

        return node.Kind == SyntaxKind.NameExpression && _symbols.TryGetValue(node, out Symbol? symbol)
            ? symbol switch
            {
                FieldSymbol => "a field",
                ParameterSymbol { Marker: ParameterMarker.Mut } => "a 'mut' parameter",
                _ => null,
            }
            : null;
    }

    private void CheckChangeablePlace(SyntaxNode value, string why)
    {
        if (TreeReader.Unwrap(value).Kind == SyntaxKind.TryExpression
            && _diagnostics.Exists(d => d.Severity == Severity.Error && d.Location.Span.Start >= value.Span.Start && d.Location.Span.End <= value.Span.End))
        {
            return;
        }

        if (PlaceRoot(value) is not { } root || !_symbols.TryGetValue(root, out Symbol? symbol))
        {
            Report(
                DiagnosticCodes.NotAChangeablePlace,
                value.Span,
                $"{why} in place, so it needs a value the caller can change: a 'var' variable, a 'mut' or 'owned' parameter, or a field of one of these. '{TextOf(value)}' is a value worked out here; store it in a 'var' first.");
            return;
        }

        if (ReportHandleErrorChanged(value) || ReportSequenceLoopChange(root, symbol) || GoesThroughKeeper(value))
        {
            return;
        }

        if (!IsChangeable(symbol))
        {
            ReportCannotChange(root, symbol);
        }
    }

    private void CheckOwnedArgument(SyntaxNode value)
    {
        if (UnsupportedHandOver(value) is { } source)
        {
            Report(
                DiagnosticCodes.NotYetSupported,
                value.Span,
                $"Handing over {source} with 'owned' is not yet supported. Instead, {OwnedCopyAdvice(value)}");
        }
    }

    private int _ownershipLaps;

    private void CheckOwnershipFlow(SyntaxNode body)
    {
        if (body.Kind != SyntaxKind.Block)
        {
            return;
        }

        var flow = new OwnershipFlow(_symbols, _file, (code, span, message, related) => Report(code, span, message, related));
        flow.Run(body);
        _ownershipLaps += flow.Laps;
    }
}
