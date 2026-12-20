using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<FunctionSymbol, string> _visitReasons = new(ReferenceEqualityComparer.Instance);

    private IEnumerable<(FunctionSymbol Function, string Reason)> DirectVisits()
    {
        foreach ((FunctionSymbol function, string reason) in _visitReasons)
        {
            yield return (function, reason);
        }

        foreach (DataTypeSymbol keeper in _dataTypes.Values.Where(d => d.IsKeeper))
        {
            foreach (MemberFunction member in keeper.Members)
            {
                yield return (member.Function, $"visits the keeper {keeper.Name}");
            }
        }
    }

    private void CheckKeeperVisits()
    {
        FindVisits();
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            if (item.Kind == SyntaxKind.KeeperDeclaration)
            {
                CheckKeeperFunctions(item);
                continue;
            }

            WalkVisits(item, null);
        }

        ReportInlineFunctionsThatVisit();
        ReportKeepersTakenApart();
        foreach ((SyntaxNode use, FunctionSymbol function) in _functionValueUses)
        {
            if (VisitReasonOf(function) is not { } reason
                || _diagnostics.Exists(d => d.Location.File == _file && d.Location.Span.Start == use.Span.Start))
            {
                continue;
            }

            Report(
                DiagnosticCodes.VisitInFunctionValue,
                use.Span,
                $"'{function.Name}' {reason}, so it cannot be passed as a value: a function value can be called from anywhere, even inside another visit. Call '{function.Name}' directly instead.",
                function.Declaration is null ? null : [Related(function, "the function is declared here")]);
        }
    }

    private void ReportKeepersTakenApart()
    {
        foreach (SyntaxNode pattern in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.Pattern && n.ChildNode(SyntaxKind.PatternList) is not null))
        {
            if (_symbols.TryGetValue(pattern, out Symbol? symbol) && symbol is CaseSymbol { Owner.IsKeeper: true } keeper)
            {
                Report(
                    DiagnosticCodes.KeeperReachedOutsideWith,
                    pattern.Span,
                    $"A keeper ({keeper.Name}) cannot be taken apart with 'match': its contents are reached only inside 'with', one visitor at a time. Visit it with 'with' and read its fields there.");
            }
        }
    }

    private void ReportInlineFunctionsThatVisit()
    {
        foreach (SyntaxNode inline in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.FunctionExpression))
        {
            foreach (SyntaxNode call in inline.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
            {
                if (!_symbols.TryGetValue(call, out Symbol? symbol) || symbol is not FunctionSymbol function || VisitReasonOf(function) is not { } reason)
                {
                    continue;
                }

                SyntaxNode callee = call.ChildNodes().First();
                TextSpan at = callee.Kind == SyntaxKind.FieldAccessExpression ? new FieldAccessSyntax(callee).Name.Span : callee.Span;
                if (_diagnostics.Exists(d => d.Location.File == _file && d.Location.Span.Start == at.Start && d.Code == DiagnosticCodes.VisitInFunctionValue.Code))
                {
                    continue;
                }

                Report(
                    DiagnosticCodes.VisitInFunctionValue,
                    at,
                    $"An inline function value cannot call '{function.Name}', which {reason}: the inline function can be called from anywhere, even inside another visit. Call '{function.Name}' directly instead.");
            }
        }
    }

    private void CheckKeeperFunctions(SyntaxNode keeper)
    {
        string name = new KeeperSyntax(keeper).Name is { IsMissing: false } token ? TextOf(token) : "keeper";
        var region = new VisitRegion($"the keeper '{name}'", KeeperFunction: true);
        foreach (SyntaxNode function in keeper.ChildNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration))
        {
            if (TreeReader.FirstTokenOf(function, TokenKind.AsyncKeyword) is { IsMissing: false } asyncKeyword)
            {
                Report(
                    DiagnosticCodes.WaitingInsideVisit,
                    asyncKeyword.Span,
                    $"A function of a keeper runs inside a visit of {region.Description}, and no one waits inside a visit, so it cannot be 'async'. Remove 'async', and do the waiting before or after the 'with' block that calls it.",
                    fixes: [new SuggestedFix("Remove 'async'", [new TextEdit(Location(RemovalOf(asyncKeyword)), string.Empty)], isMachineSafe: false)]);
            }

            foreach (SyntaxNode part in function.ChildNodes())
            {
                WalkVisits(part, part.Kind == SyntaxKind.Block ? region : null);
            }
        }
    }

    private void FindVisits()
    {
        var calls = new Dictionary<FunctionSymbol, List<(FunctionSymbol Callee, string Label)>>(ReferenceEqualityComparer.Instance);
        MemberFunction[] members = [.. _dataTypes.Values.SelectMany(d => d.Members)];
        IEnumerable<FunctionSymbol> declared = _functions.Concat(members.Where(m => !m.Owner.IsKeeper).Select(m => m.Function));
        foreach (FunctionSymbol function in declared)
        {
            if (function.Declaration is null || TreeReader.Block(function.Declaration) is not { } body)
            {
                continue;
            }

            if (body.DescendantNodesAndSelf().FirstOrDefault(n => n.Kind is SyntaxKind.WithStatement or SyntaxKind.WithExpression) is { } visit)
            {
                _visitReasons[function] = VisitReason(visit);
                continue;
            }

            var called = new List<(FunctionSymbol, string)>();
            foreach (SyntaxNode node in body.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
            {
                if (!_symbols.TryGetValue(node, out Symbol? symbol) || symbol is not FunctionSymbol callee)
                {
                    continue;
                }

                if (_fileScope.Modules?.FileOf(callee)?.Visits.TryGetValue(callee, out string? imported) == true)
                {
                    _visitReasons.TryAdd(callee, imported);
                }

                if (callee.InterfaceOwner is { } iface)
                {
                    foreach (MemberFunction implementation in members.Where(m => !m.Owner.IsKeeper && string.Equals(m.Function.Name, callee.Name, StringComparison.Ordinal)))
                    {
                        called.Add((implementation.Function, $"{iface.Name}.{callee.Name}' through an interface, and '{implementation.QualifiedName}"));
                    }

                    continue;
                }

                called.Add((callee, callee.Name));
            }

            calls[function] = called;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((FunctionSymbol function, List<(FunctionSymbol Callee, string Label)> called) in calls)
            {
                if (_visitReasons.ContainsKey(function))
                {
                    continue;
                }

                foreach ((FunctionSymbol callee, string label) in called)
                {
                    if (_visitReasons.TryGetValue(callee, out string? inner))
                    {
                        _visitReasons[function] = $"calls '{label}', which {inner}";
                        changed = true;
                        break;
                    }
                }
            }
        }
    }

    private string? VisitReasonOf(FunctionSymbol function)
    {
        if (_visitReasons.TryGetValue(function, out string? reason))
        {
            return reason;
        }

        if (_fileScope.Modules?.FileOf(function)?.Visits.TryGetValue(function, out string? imported) == true)
        {
            return imported;
        }

        if (function.InterfaceOwner is not { } iface)
        {
            return null;
        }

        foreach (MemberFunction implementation in _dataTypes.Values.Where(d => !d.IsKeeper).SelectMany(d => d.Members))
        {
            if (string.Equals(implementation.Function.Name, function.Name, StringComparison.Ordinal)
                && _visitReasons.TryGetValue(implementation.Function, out string? inner))
            {
                return $"is called through the interface '{iface.Name}', and '{implementation.QualifiedName}' {inner}";
            }
        }

        return null;
    }

    private string VisitReason(SyntaxNode visit)
    {
        string[] names = [.. new WithSyntax(visit).Targets.Select(TextOf)];
        return names.Length == 1 ? $"visits the keeper {names[0]}" : $"visits the keepers {JoinNames(names)}";
    }

    private void WalkVisits(SyntaxNode node, VisitRegion? region, bool insideInline = false)
    {
        foreach (SyntaxElement child in node.Children)
        {
            if (child is SyntaxToken token)
            {
                if (region is not null && !token.IsMissing && token.Kind is TokenKind.AwaitKeyword or TokenKind.ParallelKeyword or TokenKind.YieldKeyword)
                {
                    ReportWaitingInsideVisit(token, region);
                }

                continue;
            }

            var inner = (SyntaxNode)child;
            if (inner.Kind is SyntaxKind.WithStatement or SyntaxKind.WithExpression)
            {
                if (region is not null && !_refusedWiths.Contains(inner))
                {
                    Report(
                        DiagnosticCodes.NestedVisit,
                        inner.FirstToken.Span,
                        $"This 'with' is inside the visit of {region.Description}, and a visit cannot contain another visit. To use several keepers at once, name them all in one 'with' line, as in 'with a, b {{ … }}'.");
                }

                WalkVisits(inner, region ?? new VisitRegion(string.Join(" and ", new WithSyntax(inner).Targets.Select(t => $"'{TextOf(t)}'")), KeeperFunction: false), insideInline);
                continue;
            }

            if (region is not null && !insideInline && inner.Kind == SyntaxKind.CallExpression
                && _symbols.TryGetValue(inner, out Symbol? symbol) && symbol is FunctionSymbol function
                && VisitReasonOf(function) is { } reason)
            {
                SyntaxNode callee = inner.ChildNodes().First();
                TextSpan at = callee.Kind == SyntaxKind.FieldAccessExpression ? new FieldAccessSyntax(callee).Name.Span : callee.Span;
                Report(
                    DiagnosticCodes.NestedVisit,
                    at,
                    $"'{function.Name}' {reason}, and this call is inside the visit of {region.Description}; a visit cannot contain another visit. Call it before or after the 'with' block.");
            }

            WalkVisits(inner, region, insideInline || inner.Kind == SyntaxKind.FunctionExpression);
        }
    }

    private void ReportWaitingInsideVisit(SyntaxToken token, VisitRegion region)
    {
        string word = TextOf(token);
        string message = token.Kind switch
        {
            TokenKind.AwaitKeyword when region.KeeperFunction => $"No waiting inside a visit: a function of {region.Description} runs inside a visit, so it cannot use 'await'. Wait before or after the 'with' block that calls it.",
            TokenKind.AwaitKeyword => $"No waiting inside a visit; move the 'await' after the 'with' block that visits {region.Description}.",
            _ => $"'{word}' cannot be used inside a visit of {region.Description}: no one else can visit the keeper until the visit ends, so the visit must not pause or start other work. Move it after the 'with' block.",
        };
        Report(DiagnosticCodes.WaitingInsideVisit, token.Span, message);
    }

    private sealed record VisitRegion(string Description, bool KeeperFunction);
}
