using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly List<VisitFrame> _visitFrames = [];
    private readonly List<(SyntaxNode Use, FunctionSymbol Function)> _functionValueUses = [];
    private readonly HashSet<SyntaxNode> _refusedWiths = new(ReferenceEqualityComparer.Instance);
    private bool _inKeeperInvariant;

    private static string DataNoun(DataTypeSymbol data) => data.IsKeeper ? "keeper" : "record";

    private bool HasBrokenKeeperShape(SyntaxNode keeper) =>
        keeper.ChildTokens().Any(t => t.IsMissing)
        || keeper.ChildNodes().Any(n => n.Kind != SyntaxKind.FunctionDeclaration && (n.Kind == SyntaxKind.SkippedTokens || _broken.Contains(n)));

    private void DeclareKeeperFields(SyntaxNode keeper, DataTypeSymbol symbol)
    {
        CaseSymbol owner = symbol.Cases[0];
        foreach (SyntaxNode field in keeper.ChildNodes().Where(n => n.Kind == SyntaxKind.KeeperField))
        {
            var syntax = new KeeperFieldSyntax(field);
            if (syntax.Name is not { IsMissing: false } nameToken)
            {
                continue;
            }

            string name = TextOf(nameToken);
            if (!_broken.Contains(field))
            {
                CheckNameStyle(nameToken, "a field", field, field.Span.Start, safeToRename: false);
                if (_fileScope.Lookup(name) is FunctionSymbol { IsBuiltIn: true })
                {
                    Report(
                        DiagnosticCodes.NameAlreadyUsed,
                        nameToken.Span,
                        $"'{name}' is the name of a built-in function; inside the keeper's functions the field would hide it. Choose a different name.");
                }
            }

            AgniType type = syntax.Type is { } typeReference ? ResolveType(typeReference) : AgniType.Error;
            if (type == AgniType.Nothing)
            {
                Report(
                    DiagnosticCodes.NothingIsNotAValueType,
                    syntax.Type!.Span,
                    $"A field cannot hold Nothing, because Nothing means there is no value to keep. Remove the field '{name}', or give it a type that holds a value.");
                type = AgniType.Error;
            }

            var fieldSymbol = new FieldSymbol(name, type, owner, owner.Fields.Count, field, nameToken.Span);
            _symbols[field] = fieldSymbol;
            if (owner.FindField(name) is { } twice)
            {
                Report(
                    DiagnosticCodes.FieldDeclaredTwice,
                    nameToken.Span,
                    $"'{owner.Name}' already has a field named '{name}'; every field needs its own name.",
                    [Related(twice.NameSpan, "the first one is here")]);
                continue;
            }

            owner.Add(fieldSymbol);
        }
    }

    private void CheckKeeperInvariants()
    {
        foreach (SyntaxNode node in _tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.KeeperDeclaration))
        {
            if (!_symbols.TryGetValue(node, out Symbol? found) || found is not DataTypeSymbol { IsKeeper: true } keeper || _brokenData.Contains(keeper))
            {
                continue;
            }

            var context = new BodyContext(keeper.Name, AgniType.Nothing, IsTest: false, node, null) { Owner = keeper };
            _body = context;
            _scope = new Scope(ScopeKind.Function, _fileScope);
            DeclareOwnerFields(context);
            _inKeeperInvariant = true;
            try
            {
                foreach (SyntaxNode invariant in new KeeperSyntax(node).Invariants)
                {
                    if (_broken.Contains(invariant) || TreeReader.FirstExpression(invariant) is not { } condition || TreeReader.IsAlreadyReported(condition))
                    {
                        continue;
                    }

                    _promise = new PromiseContext(IsEnsures: false, keeper.Name, AgniType.Nothing) { Keyword = "invariant" };
                    try
                    {
                        CheckCondition(condition, "invariant");
                    }
                    finally
                    {
                        _promise = null;
                        _insideOld = false;
                    }
                }
            }
            finally
            {
                _inKeeperInvariant = false;
                _scope = _fileScope;
                _body = null;
            }
        }
    }

    private bool IsVisitedKeeper(Symbol symbol) =>
        symbol.Type.Data is { IsKeeper: true }
        && _visitFrames.Exists(frame => frame.InlineDepth == _inlineFunctions.Count && frame.Targets.Contains(symbol));

    private bool IsVisitedOutsideInline(Symbol symbol) =>
        _visitFrames.Exists(frame => frame.InlineDepth != _inlineFunctions.Count && frame.Targets.Contains(symbol));

    private bool IsKeeperOutsideVisit(SyntaxNode root, Symbol symbol) =>
        root.Kind == SyntaxKind.NameExpression && symbol.Type.Data is { IsKeeper: true } && !IsVisitedKeeper(symbol);

    private bool GoesThroughKeeper(SyntaxNode place)
    {
        SyntaxNode current = TreeReader.Unwrap(place);
        while (current.Kind == SyntaxKind.FieldAccessExpression && TreeReader.FirstExpression(current) is { } target)
        {
            if ((_types.TryGetValue(current, out AgniType? currentType) && currentType.Data is { IsKeeper: true })
                || (_types.TryGetValue(target, out AgniType? targetType) && targetType.Data is { IsKeeper: true })
                || (_symbols.TryGetValue(current, out Symbol? field) && field is FieldSymbol { Owner.Owner.IsKeeper: true }))
            {
                return true;
            }

            current = TreeReader.Unwrap(target);
        }

        return current.Kind == SyntaxKind.NameExpression
            && _symbols.TryGetValue(current, out Symbol? symbol)
            && symbol.Type.Data is { IsKeeper: true };
    }

    private string NormalizedKeeperPath(SyntaxNode node)
    {
        SyntaxNode inner = TreeReader.Unwrap(node);
        if (inner.Kind == SyntaxKind.FieldAccessExpression
            && TreeReader.FirstExpression(inner) is { } target
            && inner.ChildTokens().LastOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName) is { IsMissing: false } fieldToken)
        {
            return NormalizedKeeperPath(target) + "." + TextOf(fieldToken);
        }

        if (inner.Kind == SyntaxKind.NameExpression && inner.FirstToken is { IsMissing: false } nameToken)
        {
            return TextOf(nameToken);
        }

        return TextOf(inner).Trim();
    }

    private bool IsSuppressedByRefusedWith(SyntaxNode inner, Symbol? symbol)
    {
        string path = NormalizedKeeperPath(inner);
        return _visitFrames.Exists(frame =>
            frame.InlineDepth == _inlineFunctions.Count
            && ((symbol is not null && frame.RefusedSymbols.Contains(symbol)) || frame.RefusedPaths.Contains(path)));
    }

    private bool ReportKeeperReachedOutsideWith(SyntaxNode target, AgniType targetType, SyntaxToken nameToken)
    {
        if (targetType.Data is not { IsKeeper: true } keeper)
        {
            return false;
        }

        SyntaxNode inner = TreeReader.Unwrap(target);
        string written = TextOf(target);
        var span = TextSpan.FromBounds(target.Span.Start, nameToken.Span.End);
        Symbol? symbol = inner.Kind == SyntaxKind.NameExpression && _symbols.TryGetValue(inner, out Symbol? named) ? named : null;
        bool visited = symbol is not null && IsVisitedKeeper(symbol);
        if (_promise is not null && !_inKeeperInvariant)
        {
            if (visited && _visitFrames.Exists(frame => frame.InPromise && frame.Targets.Contains(symbol!)))
            {
                return false;
            }

            Report(
                DiagnosticCodes.KeeperInPromise,
                span,
                $"A promise cannot read the keeper '{written}': reading a keeper needs a visit, which is a side effect, and checking a promise must not change what the program does. Keep the value in a 'let' inside 'with' and check it with 'assert'.");
            return true;
        }

        if (visited || IsSuppressedByRefusedWith(inner, symbol))
        {
            return false;
        }

        string message;
        if (symbol is not null && IsVisitedOutsideInline(symbol))
        {
            message = $"An inline function cannot reach the keeper '{written}', even inside 'with {written} {{ … }}': it could run after the visit has ended. Read what it needs into a 'let' before the inline function.";
        }
        else if (inner.Kind == SyntaxKind.NameExpression)
        {
            message = $"'{written}' is a keeper ({keeper.Name}), and a keeper's contents are reached only inside 'with {written} {{ … }}', one visitor at a time.";
        }
        else
        {
            string suggested = SuggestedName(inner);
            message = $"'{written}' is a keeper ({keeper.Name}), and a keeper's contents are reached only inside 'with', which names a 'let' value or parameter. Write 'let {suggested} = {written}' first, then 'with {suggested} {{ … }}'.";
        }

        Report(DiagnosticCodes.KeeperReachedOutsideWith, span, message);
        return true;
    }

    private AgniType? CheckKeeperCallOutsideWith(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType receiverType)
    {
        if (receiverType.Data is not { IsKeeper: true } keeper || !ReportKeeperReachedOutsideWith(receiver, receiverType, nameToken))
        {
            return null;
        }

        CheckArgumentsQuietly(arguments);
        if (keeper.FindMember(TextOf(nameToken)) is not { } member)
        {
            return AgniType.Error;
        }

        _symbols[call] = member.Function;
        if (call.ChildNodes().FirstOrDefault() is { } callee)
        {
            _symbols[callee] = member.Function;
        }

        return member.Function.ReturnType;
    }

    private void ReportMemberCalledFromInline(SyntaxNode call, FunctionSymbol function)
    {
        if (_inlineFunctions.Count == 0 || _body?.Owner is not { } owner
            || !owner.Members.Any(m => ReferenceEquals(m.Function, function)))
        {
            return;
        }

        if (!owner.IsKeeper)
        {
            if (!function.ChangesOwner)
            {
                ReportNotYetSupported(call.Span, $"Calling the record's own function '{function.Name}' inside an inline function is");
            }

            return;
        }

        Report(
            DiagnosticCodes.KeeperReachedOutsideWith,
            call.Span,
            $"'{function.Name}' is a function of the keeper '{owner.Name}', and an inline function cannot call it: the inline function could run after the visit has ended.");
    }

    private void ReportKeeperFieldInPromise(SyntaxNode expression, Symbol symbol)
    {
        if (symbol is not FieldSymbol { Owner.Owner.IsKeeper: true } field || _promise is null || _inKeeperInvariant)
        {
            return;
        }

        if (!_promise.OnLoop && _body?.Owner is { IsKeeper: true } owner && ReferenceEquals(field.Owner.Owner, owner))
        {
            return;
        }

        Report(
            DiagnosticCodes.KeeperInPromise,
            expression.Span,
            $"A promise cannot read the keeper's field '{field.Name}': reading a keeper is a side effect, and checking a promise must not change what the program does. Check it with 'assert' in the body instead.");
    }

    private bool ReportKeeperAssignedWhole(SyntaxNode place, AgniType targetType)
    {
        RecordGenericRule(place, targetType, GenericTypeRule.ReplaceKeeper);
        if (targetType.Data is not { IsKeeper: true } keeper)
        {
            return false;
        }

        Report(
            DiagnosticCodes.KeeperAssignedWhole,
            place.Span,
            $"'{TextOf(place)}' holds a keeper ({keeper.Name}), and a keeper is not replaced as a whole. Change its fields inside 'with' instead, or keep the other keeper in a new 'let' value.");
        return true;
    }

    private bool ReportKeeperCompared(SyntaxToken op, AgniType leftType, AgniType rightType)
    {
        AgniType? holder = ContainsKeeper(leftType) ? leftType : ContainsKeeper(rightType) ? rightType : null;
        if (holder is null)
        {
            return false;
        }

        Report(
            DiagnosticCodes.KeeperComparedOrPrinted,
            op.Span,
            $"'{TextOf(op)}' cannot compare {Holding(holder).TrimEnd(',')}: a keeper is a handle to values that can change. Compare its fields inside 'with' instead.");
        return true;
    }

    private bool ReportKeeperCompared(SyntaxElement at, AgniType item)
    {
        if (!ContainsKeeper(item))
        {
            return false;
        }

        Report(
            DiagnosticCodes.KeeperComparedOrPrinted,
            at.Span,
            $"This compares the items with '==', and '==' cannot compare {Holding(item).TrimEnd(',')}: a keeper is a handle to values that can change.");
        return true;
    }

    private bool ReportKeeperPrinted(SyntaxNode inserted, AgniType type)
    {
        if (!ContainsKeeper(type))
        {
            return false;
        }

        Report(
            DiagnosticCodes.KeeperComparedOrPrinted,
            inserted.Span,
            $"{Capitalised(Holding(type, midSentence: true))} cannot be inserted into a text: a keeper is a handle to values that can change. Insert its fields inside 'with' instead.");
        return true;
    }

    private string Holding(AgniType type, bool midSentence = false) =>
        type.Data is { IsKeeper: true }
            ? $"keepers ({ShownType(type)})"
            : $"{WithShownArticle(type)}, which holds a keeper{(midSentence ? "," : string.Empty)}";

    private static bool ContainsKeeper(AgniType type) => ContainsKeeper(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));

    private static bool ContainsKeeper(AgniType type, HashSet<AgniType> seen)
    {
        if (type.Data is { IsKeeper: true })
        {
            return true;
        }

        switch (type.Kind)
        {
            case TypeKind.List or TypeKind.Set or TypeKind.Option:
                return type.Element is { } element && ContainsKeeper(element, seen);
            case TypeKind.Map:
                return (type.Key is { } key && ContainsKeeper(key, seen)) || (type.Element is { } value && ContainsKeeper(value, seen));
            case TypeKind.Result:
                return (type.Element is { } success && ContainsKeeper(success, seen)) || (type.Failure is { } failure && ContainsKeeper(failure, seen));
            default:
                break;
        }

        if (!type.IsData || type.Data is null || !seen.Add(type))
        {
            return false;
        }

        return type.Data.Cases.SelectMany(c => c.Fields).Any(field => ContainsKeeper(field.Type, seen));
    }

    private void CheckWithStatement(SyntaxNode node)
    {
        (HashSet<Symbol> targets, HashSet<Symbol> refusedSymbols, HashSet<string> refusedPaths) = CheckWithStart(node);
        _visitFrames.Add(new VisitFrame(targets, refusedSymbols, refusedPaths, _inlineFunctions.Count, _promise is not null));
        try
        {
            if (TreeReader.Block(node) is { Kind: SyntaxKind.Block } body)
            {
                CheckStatements(body);
            }
        }
        finally
        {
            _visitFrames.RemoveAt(_visitFrames.Count - 1);
        }
    }

    private (AgniType? Type, SyntaxNode? Value) CheckWithTail(SyntaxNode node, AgniType? expected)
    {
        (AgniType? type, SyntaxNode? value) = CheckVisitBlock(node, expected);
        if (type is not null)
        {
            _types[node] = type;
        }

        return (type, value);
    }

    private AgniType CheckWithValue(SyntaxNode node, AgniType? expected)
    {
        (AgniType? type, _) = CheckVisitBlock(node, expected);
        if (type is not null)
        {
            return type;
        }

        Report(
            DiagnosticCodes.NoValueToUse,
            node.FirstToken.Span,
            "This 'with' is used as a value, but it never gives one: its block always leaves with 'return', 'break' or 'continue' first. Write the 'with' as a statement on a line of its own.");
        return AgniType.Error;
    }

    private (AgniType? Type, SyntaxNode? Value) CheckVisitBlock(SyntaxNode node, AgniType? expected)
    {
        (HashSet<Symbol> targets, HashSet<Symbol> refusedSymbols, HashSet<string> refusedPaths) = CheckWithStart(node);
        _visitFrames.Add(new VisitFrame(targets, refusedSymbols, refusedPaths, _inlineFunctions.Count, _promise is not null));
        try
        {
            if (TreeReader.Block(node) is not { Kind: SyntaxKind.Block } body)
            {
                return (AgniType.Error, null);
            }

            (AgniType? type, SyntaxNode? value) = CheckValueBlock(body, expected);
            if (expected?.Plain == AgniType.Byte && type == AgniType.IntType && value is not null && IsWrittenWholeNumber(value))
            {
                if (!ExpectType(expected, type, value, $"This 'with' block must give {expected}")
                    || TypeOfRecorded(value)?.Plain != AgniType.Byte)
                {
                    return (AgniType.Error, value);
                }

                return (expected, value);
            }

            return (type, value);
        }
        finally
        {
            _visitFrames.RemoveAt(_visitFrames.Count - 1);
        }
    }

    private (HashSet<Symbol> Targets, HashSet<Symbol> RefusedSymbols, HashSet<string> RefusedPaths) CheckWithStart(SyntaxNode node)
    {
        SyntaxToken keyword = node.FirstToken;
        if (_promise is not null)
        {
            _refusedWiths.Add(node);
            Report(
                DiagnosticCodes.KeeperInPromise,
                keyword.Span,
                $"A {(_inKeeperInvariant ? "keeper's invariant" : "promise")} cannot contain a 'with' block: visiting a keeper is a side effect, and checking it must not change what the program does.");
        }
        else if (_inlineFunctions.Count > 0)
        {
            _refusedWiths.Add(node);
            Report(
                DiagnosticCodes.VisitInFunctionValue,
                keyword.Span,
                "An inline function value cannot contain a 'with' block: it can be called from anywhere, even inside another visit. Visit the keeper in a named function and call that instead.");
        }

        var targets = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        var refusedSymbols = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        var refusedPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode target in new WithSyntax(node).Targets)
        {
            CheckWithTarget(node, target, targets, refusedSymbols, refusedPaths);
        }

        return (targets, refusedSymbols, refusedPaths);
    }

    private void CheckWithTarget(
        SyntaxNode node,
        SyntaxNode target,
        HashSet<Symbol> targets,
        HashSet<Symbol> refusedSymbols,
        HashSet<string> refusedPaths)
    {
        SyntaxNode inner = TreeReader.Unwrap(target);
        if (TreeReader.IsAlreadyReported(inner) || inner.FirstToken.IsMissing)
        {
            return;
        }

        AgniType type = CheckValue(target);
        if (type.IsError)
        {
            return;
        }

        string written = TextOf(target);
        if (inner.Kind != SyntaxKind.NameExpression)
        {
            if (type.Data is { IsKeeper: true })
            {
                refusedPaths.Add(NormalizedKeeperPath(inner));
            }

            string message = type.Data is { IsKeeper: true }
                ? $"'with' names a keeper by a plain name, not '{written}'. Write 'let {SuggestedName(inner)} = {written}' before the 'with', then 'with {SuggestedName(inner)} {{ … }}'."
                : $"'with' names keepers by their plain names; '{written}' is {WithArticle(type)}, not a keeper.";
            Report(DiagnosticCodes.WithTargetNotAllowed, target.Span, message);
            return;
        }

        if (type.Data is not { IsKeeper: true })
        {
            Report(
                DiagnosticCodes.WithTargetNotAllowed,
                target.Span,
                $"'with' visits keepers, and '{written}' is {WithArticle(type)}, not a keeper.");
            return;
        }

        if (!_symbols.TryGetValue(inner, out Symbol? symbol))
        {
            return;
        }

        string? problem = symbol switch
        {
            LocalSymbol { Kind: SymbolKind.LetValue } or ParameterSymbol { Marker: ParameterMarker.None } => null,
            LocalSymbol { Kind: SymbolKind.VarVariable } => $"'{written}' is a 'var'; 'with' names a 'let' value or a parameter. Declare it with 'let', since a keeper is never replaced as a whole.",
            LocalSymbol { Kind: SymbolKind.LoopValue } => $"'{written}' is a loop's value; 'with' names a 'let' value or a parameter. Write 'let {written}_now = {written}' first, then 'with {written}_now {{ … }}'.",
            ParameterSymbol parameter => $"'{written}' is a '{(parameter.Marker == ParameterMarker.Mut ? "mut" : "owned")}' parameter; 'with' names a 'let' value or a parameter without 'mut' or 'owned'.",
            FieldSymbol => $"'{written}' is a field; 'with' names a 'let' value or a parameter.",
            _ => $"'with' names a 'let' value or a parameter, and '{written}' is neither.",
        };
        if (problem is not null)
        {
            refusedSymbols.Add(symbol);
            Report(DiagnosticCodes.WithTargetNotAllowed, target.Span, problem, symbol.Declaration is null ? null : [Related(symbol.NameSpan, "declared here")]);
            return;
        }

        if (targets.Add(symbol))
        {
            return;
        }

        SuggestedFix[]? fixes = null;
        int index = IndexOfChild(node, target);
        if (index > 0 && node.Children[index - 1] is SyntaxToken { Kind: TokenKind.Comma, IsMissing: false } comma)
        {
            fixes = [new SuggestedFix($"Remove the second '{written}'", [new TextEdit(Location(TextSpan.FromBounds(comma.Span.Start, target.Span.End)), string.Empty)], isMachineSafe: true)];
        }

        Report(
            DiagnosticCodes.WithTargetTwice,
            target.Span,
            $"'{written}' is already named in this 'with' line; each keeper is named once.",
            fixes: fixes);
    }

    private static int IndexOfChild(SyntaxNode parent, SyntaxNode child)
    {
        for (int i = 0; i < parent.Children.Count; i++)
        {
            if (ReferenceEquals(parent.Children[i], child))
            {
                return i;
            }
        }

        return -1;
    }

    private string SuggestedName(SyntaxNode path) =>
        path.Kind == SyntaxKind.FieldAccessExpression && path.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Name) is { IsMissing: false } last
            ? TextOf(last)
            : "keeper";

    private sealed record VisitFrame(
        HashSet<Symbol> Targets,
        HashSet<Symbol> RefusedSymbols,
        HashSet<string> RefusedPaths,
        int InlineDepth,
        bool InPromise);
}
