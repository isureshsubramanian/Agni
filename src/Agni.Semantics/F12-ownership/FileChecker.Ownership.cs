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
            "'mut fn' is a record's own function that changes the record's fields, and this function is not inside a record. To change a value the function is given, mark that parameter instead: 'fn add_line(mut order: Order, line: Line)'.",
            fixes: [new SuggestedFix("Remove 'mut'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: true)]);
    }

    private void ReportMutFunctionGivingValue(SyntaxNode? returnTypeNode, AgniType returnType)
    {
        if (returnTypeNode is null || returnType.Kind is TypeKind.Nothing or TypeKind.Error || _broken.Contains(returnTypeNode))
        {
            return;
        }

        ReportNotYetSupported(returnTypeNode.Span, "A 'mut fn' that also gives back a value is");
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
            ? $"'{name}' does not change the value before the dot, so the call is written without 'mut'. 'mut' in front of a line is only for a record's 'mut fn'."
            : $"'mut' in front of a line marks a call that changes the value before the dot, as in 'mut order.add_line(line)'. To change an argument, write 'mut' in front of that argument, as in 'add_line(mut order, line)'.";
        bool hasMarkedParameters = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? callee)
            && callee is FunctionSymbol { Parameters: var parameters } && parameters.Any(p => p.Marker != ParameterMarker.None);
        Report(
            DiagnosticCodes.MarkerDoesNotMatch,
            mutKeyword.Span,
            message,
            fixes: [new SuggestedFix("Remove 'mut'", [new TextEdit(Location(RemovalOf(mutKeyword)), string.Empty)], isMachineSafe: !hasMarkedParameters && type.Kind == TypeKind.Nothing)]);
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
                ? $"'{name}' is a 'mut fn': it changes the record. A call that changes a value is written on a line of its own with 'mut' in front: 'mut {TextOf(call)}'."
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
        if (ReferenceEquals(call, _statementCall))
        {
            fixes =
            [
                new SuggestedFix(
                    "Write 'mut' in front of the call",
                    [new TextEdit(Location(new TextSpan(call.Span.Start, 0)), "mut ")],
                    isMachineSafe: IsChangeablePlace(receiver)),
            ];
        }

        string what = function.IsBuiltIn ? $"'.{function.Name}()' changes '{receiverText}' in place" : $"'{function.Name}' is a 'mut fn': it changes '{receiverText}'";
        Report(
            DiagnosticCodes.MutMissingAtCall,
            call.Span,
            fixes is null
                ? $"{what}. A call that changes a value is written on a line of its own with 'mut' in front: 'mut {TextOf(call)}'."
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
        string word = parameter.Marker == ParameterMarker.Mut ? "mut" : "owned";
        if (marker is null)
        {
            bool safe = parameter.Marker == ParameterMarker.Mut ? IsChangeablePlace(value) : IsHandOverable(value);
            string message = parameter.Marker == ParameterMarker.Mut
                ? $"'{function.Name}' changes its parameter '{parameter.Name}' in place, so the call says so: write 'mut {TextOf(value)}'."
                : $"'{function.Name}' takes over its parameter '{parameter.Name}', so the call says so: write 'owned {TextOf(value)}'. After the call it can no longer be used here.";
            Report(
                parameter.Marker == ParameterMarker.Mut ? DiagnosticCodes.MutMissingAtCall : DiagnosticCodes.OwnedMissingAtCall,
                value.Span,
                message,
                declared,
                [new SuggestedFix($"Write '{word}' in front of '{TextOf(value)}'", [new TextEdit(Location(new TextSpan(value.Span.Start, 0)), word + " ")], isMachineSafe: safe)]);
            return;
        }

        if (parameter.Marker == ParameterMarker.None)
        {
            string what = function.IsBuiltIn || function.Foreign is not null ? $"'{function.Name}'" : $"Parameter '{parameter.Name}' of '{function.Name}'";
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                marker.Span,
                function.IsBuiltIn || function.Foreign is not null
                    ? $"{what} neither changes nor takes over its arguments, so the call has no '{TextOf(marker)}'."
                    : $"{what} is neither 'mut' nor 'owned', so the call has no '{TextOf(marker)}'.",
                declared,
                [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(RemovalOf(marker)), string.Empty)], isMachineSafe: true)]);
            return;
        }

        Report(
            DiagnosticCodes.MarkerDoesNotMatch,
            marker.Span,
            $"Parameter '{parameter.Name}' of '{function.Name}' is '{word}', so the call writes '{word}', not '{TextOf(marker)}'.",
            declared,
            [new SuggestedFix($"Write '{word}'", [new TextEdit(Location(marker.Span), word)], isMachineSafe: parameter.Marker == ParameterMarker.Mut ? IsChangeablePlace(value) : IsHandOverable(value))]);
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

    private bool IsHandOverable(SyntaxNode value)
    {
        SyntaxNode node = TreeReader.Unwrap(value);
        return node.Kind != SyntaxKind.FieldAccessExpression
            && !(node.Kind == SyntaxKind.NameExpression && _symbols.TryGetValue(node, out Symbol? symbol)
                && (symbol.Kind == SymbolKind.Field || symbol is ParameterSymbol { Marker: ParameterMarker.Mut }));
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
        SyntaxNode node = TreeReader.Unwrap(value);
        if (node.Kind == SyntaxKind.FieldAccessExpression && PlaceRoot(node) is not null)
        {
            ReportNotYetSupported(value.Span, "Handing over a field with 'owned' is");
            return;
        }

        if (node.Kind == SyntaxKind.NameExpression && _symbols.TryGetValue(node, out Symbol? symbol))
        {
            if (symbol.Kind == SymbolKind.Field)
            {
                ReportNotYetSupported(value.Span, "Handing over a field with 'owned' is");
            }
            else if (symbol is ParameterSymbol { Marker: ParameterMarker.Mut })
            {
                ReportNotYetSupported(value.Span, "Handing over a 'mut' parameter with 'owned' is");
            }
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
