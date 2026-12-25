using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckRuleCalls()
    {
        foreach (RangeTypeSymbol range in _rangeTypes.Values)
        {
            foreach (SyntaxNode call in range.Rule.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
            {
                if (_symbols.TryGetValue(call, out Symbol? symbol) && symbol is FunctionSymbol { IsBuiltIn: false, Foreign: null } function
                    && RuleCallReason(function, range, []) is { } reason)
                {
                    Report(DiagnosticCodes.RangeRuleCallMayStop, call.Span,
                        $"{reason}. Use a simple crash-free helper: guard arithmetic, remove loops and recursion, use .get(i) instead of indexing, and handle absent values without .unwrap().");
                }
                else if (RuleReadReason(call) is { } read)
                {
                    Report(DiagnosticCodes.RangeRuleCallMayStop, call.Span, $"The rule {read}.");
                }
            }
        }
    }

    private string? RuleReadReason(SyntaxNode call) =>
        _jsonCalls.TryGetValue(call, out JsonCall? json) && json.Reads && JsonTypes.RuleInside(json.Type) is { } inside
            ? $"reads JSON into {json.Type}, which checks the rule of {inside.Name}; a rule may read only types without rules of their own"
            : null;

    private string? RuleCallReason(FunctionSymbol function, RangeTypeSymbol range, HashSet<FunctionSymbol> path)
    {
        if (_fileScope.Modules?.FileOf(function) is not null) return $"'{function.Name}' is declared in another file and its use in a type rule cannot be checked here";
        if (!path.Add(function)) return $"{function.Name} calls itself";
        try
        {
            if (function.Parameters.Any(p => p.Type.Kind == TypeKind.Range && !ReferenceEquals(p.Type.Range, range)))
                return $"{function.Name} takes a range parameter whose rule may fail";
            if (HasRequires(function)) return $"{function.Name} has a requires promise that may fail";
            if (function.Declaration is not { } declaration) return $"{function.Name} has no body that can be checked";
            string? arithmetic = null;
            int arithmeticOffset = int.MaxValue;
            CheckRuleStops(declaration, range, [], (operation, guard, _) =>
            {
                if (operation.Span.Start < arithmeticOffset)
                {
                    arithmeticOffset = operation.Span.Start;
                    arithmetic = operation.Kind == TokenKind.Name
                        ? $"{function.Name} could look for an empty text at line {_tree.File.GetLine(operation.Span.Start)}; {(guard.Length > 0 ? "add the guard " + guard : "write the text to look for in quotes")}"
                        : $"{function.Name} could {(operation.Kind is TokenKind.LessLess or TokenKind.GreaterGreater ? "use an out-of-range shift count" : "overflow or divide by zero")} at line {_tree.File.GetLine(operation.Span.Start)}; add the guard {guard}";
                }
            });
            foreach (SyntaxNode node in declaration.DescendantNodesAndSelf())
            {
                if (node.Span.Start > arithmeticOffset) return arithmetic;
                if (_rangeChecks.TryGetValue(node, out RangeTypeSymbol? target) && !ReferenceEquals(target, range))
                    return $"{function.Name} converts to {target.Name}, whose rule may fail";
                string? reason = node.Kind switch
                {
                    SyntaxKind.ForStatement or SyntaxKind.WhileStatement or SyntaxKind.QuantifierExpression => "has a loop",
                    SyntaxKind.IndexExpression => "uses indexing; use .get(i)",
                    SyntaxKind.AssertStatement => "has an assert that may fail",
                    SyntaxKind.AssignmentStatement or SyntaxKind.MutCallStatement => "changes a value whose bounds cannot be established",
                    SyntaxKind.Promise => "has a promise that may fail",
                    _ => null,
                };
                if (reason is not null) return $"{function.Name} {reason}";
                if (node.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(node, out Symbol? symbol) && symbol is FunctionSymbol called)
                {
                    if (called == BuiltIns.Round) return $"{function.Name} rounds a Float to Int without a proven bound";
                    if (RuleReadReason(node) is { } read) return $"{function.Name} {read}";
                    if (called == BuiltIns.Unwrap) return $"{function.Name} calls .unwrap()";
                    if (called.Foreign is not null) return $"{function.Name} calls a .NET function";
                    if (!called.IsBuiltIn && RuleCallReason(called, range, path) is { } nested)
                        return $"{function.Name} calls {called.Name}, which {nested}";
                }
            }

            return arithmetic;
        }
        finally
        {
            path.Remove(function);
        }
    }
}
