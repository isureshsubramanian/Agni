using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly string CommentStart = new('/', 2);

    private readonly HashSet<Symbol> _letsThatChange = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<FunctionSymbol> _functionsThatShouldBeMut = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Diagnostic Error, Symbol Value)> _frozenOnLets = [];
    private SyntaxNode? _finalStatementOfValueFunction;
    private SyntaxNode? _currentBlock;
    private readonly List<(int Index, SyntaxToken NameToken)> _styleRenames = [];

    private void CheckBody(SyntaxNode body, BodyContext context, IReadOnlyList<ParameterSymbol> parameters)
    {
        _body = context;
        _typeParameters = context.TypeParameters;
        _scope = new Scope(ScopeKind.Function, _fileScope);
        DeclareOwnerFields(context);
        foreach (ParameterSymbol parameter in parameters)
        {
            DeclareLocal(parameter);
        }

        int before = _diagnostics.Count;
        CheckSequenceHeader(body, context, parameters);
        CheckPromises(context);

        bool needsReturn = !context.IsSequence && !context.IsTest && context.ReturnType.Kind is not (TypeKind.Nothing or TypeKind.Error);
        _finalStatementOfValueFunction = null;
        if (needsReturn && body.Kind == SyntaxKind.Block && TreeReader.LastStatement(body) is { Kind: SyntaxKind.ExpressionStatement } last
            && TreeReader.FirstExpression(last) is not null)
        {
            _finalStatementOfValueFunction = last;
        }

        if (body.Kind == SyntaxKind.Block)
        {
            CheckStatements(body);
        }

        if (needsReturn && !context.MisplacedYield && !HasSyntaxErrors(body) && !EndsWithReturn(body) && !FollowedByStrayLines(context.Declaration))
        {
            ReportMissingReturn(body, context);
        }

        if (context.IsSequence && !context.HasYield && !HasSyntaxErrors(body) && !_diagnostics.Skip(before).Any(d => d.Severity == Severity.Error))
        {
            ReportMissingYield(context);
        }

        CheckOwnershipFlow(body);
        NoteCollectionCopies(body);

        _scope = _fileScope;
        _body = null;
        _typeParameters = [];
        _finalStatementOfValueFunction = null;
    }

    private bool FollowedByStrayLines(SyntaxNode declaration)
    {
        bool after = false;
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            if (after)
            {
                return item.Kind == SyntaxKind.SkippedTokens;
            }

            after = ReferenceEquals(item, declaration);
        }

        return false;
    }

    private bool HasSyntaxErrors(SyntaxNode body) =>
        _tree.Diagnostics.Any(d => d.Severity == Severity.Error
            && d.Location.Span.Start >= body.Span.Start
            && d.Location.Span.Start <= body.Span.End);

    private void ReportMissingReturn(SyntaxNode body, BodyContext context)
    {
        TextSpan at = context.NameToken is { IsMissing: false } name ? name.Span : context.Declaration.FirstToken.Span;
        var related = new List<RelatedLocation>();
        if (body.LastToken is { IsMissing: false, Kind: TokenKind.CloseBrace } close)
        {
            related.Add(Related(close.Span, "the function can reach its end here without 'return'"));
        }

        var fixes = new List<SuggestedFix>();
        if (_finalStatementOfValueFunction is { } last && TreeReader.FirstExpression(last) is { } value
            && TypeOfRecorded(value) == context.ReturnType)
        {
            related.Add(Related(at, "the function's return type is declared here"));
            at = value.Span;
            fixes.Add(new SuggestedFix(
                "Add 'return' in front of the last line",
                [new TextEdit(Location(new TextSpan(last.Span.Start, 0)), "return ")],
                isMachineSafe: true));
        }

        Report(
            DiagnosticCodes.MissingReturn,
            at,
            $"Function '{context.Name}' says it gives back {context.ReturnType}, but it can reach its end without 'return'.",
            related,
            fixes);
    }

    private AgniType TypeOfRecorded(SyntaxNode expression) =>
        _types.TryGetValue(expression, out AgniType? type) ? type : AgniType.Error;

    private bool EndsWithReturn(SyntaxNode? block)
    {
        if (block is null || block.Kind != SyntaxKind.Block)
        {
            return true;
        }

        SyntaxNode? last = FirstLeavingStatement(block) ?? TreeReader.LastStatement(block);
        if (last is null)
        {
            return false;
        }

        switch (last.Kind)
        {
            case SyntaxKind.ReturnStatement:
            case SyntaxKind.NotYetSupported:
            case SyntaxKind.SkippedTokens:
                return true;
            case SyntaxKind.WithStatement:
                return EndsWithReturn(TreeReader.Block(last));
            case SyntaxKind.ExpressionStatement:
                SyntaxNode? expression = TreeReader.FirstExpression(last);
                if (expression is null || TreeReader.IsAlreadyReported(expression))
                {
                    return true;
                }

                SyntaxNode inner = TreeReader.Unwrap(expression);
                return (inner.Kind == SyntaxKind.IfExpression && IfAlwaysReturns(inner))
                    || (inner.Kind == SyntaxKind.MatchExpression && MatchAlwaysReturns(inner));
            default:
                return false;
        }
    }

    private bool IfAlwaysReturns(SyntaxNode ifExpression)
    {
        if (ifExpression.ChildNode(SyntaxKind.ElseClause) is null)
        {
            return false;
        }

        foreach (SyntaxNode block in BranchBlocks(ifExpression))
        {
            if (!EndsWithReturn(block))
            {
                return false;
            }
        }

        return true;
    }

    private bool IfAlwaysLeaves(SyntaxNode ifExpression) =>
        ifExpression.ChildNode(SyntaxKind.ElseClause) is not null && BranchBlocks(ifExpression).All(BlockAlwaysLeaves);

    private bool BlockAlwaysLeaves(SyntaxNode block)
    {
        return block.Kind == SyntaxKind.Block && FirstLeavingStatement(block) is not null;
    }

    private static IEnumerable<SyntaxNode> BranchBlocks(SyntaxNode ifExpression)
    {
        if (ifExpression.ChildNode(SyntaxKind.Block) is { } thenBlock)
        {
            yield return thenBlock;
        }

        foreach (SyntaxNode clause in ifExpression.ChildNodes().Where(n => n.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause))
        {
            if (TreeReader.Block(clause) is { } block)
            {
                yield return block;
            }
        }
    }

    private void DeclareLocal(Symbol symbol)
    {
        if (symbol.Name.Length == 0)
        {
            return;
        }

        if (_fileScope.Modules?.Contains(symbol.Name) == true)
        {
            Report(DiagnosticCodes.ModuleNameConflict, symbol.NameSpan,
                $"'{symbol.Name}' is already the name of a module used by this file.",
                fixes: [new SuggestedFix("Rename the local declaration",
                    [new TextEdit(Location(symbol.NameSpan), symbol.Name + "_value")], isMachineSafe: false)]);
        }
        else if (LibraryModuleNamed(symbol.Name) is not null)
        {
            Report(DiagnosticCodes.ModuleNameConflict, symbol.NameSpan, LibraryNameClash(symbol.Name),
                fixes: [new SuggestedFix("Rename the local declaration",
                    [new TextEdit(Location(symbol.NameSpan), symbol.Name + "_value")], isMachineSafe: false)]);
        }
        else if (_scope.LookupInsideFunction(symbol.Name) is { } earlier)
        {
            Report(
                DiagnosticCodes.NameAlreadyUsed,
                symbol.NameSpan,
                $"'{symbol.Name}' is already used in this function; inside one function a name can mean only one thing. Choose a different name.",
                earlier.NameSpan.IsEmpty && earlier.Declaration is null ? null : [Related(earlier.NameSpan, "it is first declared here")]);
        }
        else if (_fileScope.Lookup(symbol.Name) is FunctionSymbol function)
        {
            Report(
                DiagnosticCodes.NameAlreadyUsed,
                symbol.NameSpan,
                symbol.Declaration is { Kind: SyntaxKind.Pattern }
                    ? MatchBindingNamedLikeFunction(symbol.Name, function.IsBuiltIn)
                    : function.IsBuiltIn
                    ? $"'{symbol.Name}' is the name of a built-in function; choose a different name."
                    : $"'{symbol.Name}' is already the name of a function in this file; choose a different name.",
                function.IsBuiltIn ? null : [Related(function, "the function is declared here")]);
        }

        _scope.TryDeclare(symbol);
        if (_inlineFunctions.Count > 0)
        {
            _inlineFunctions.Peek().Declared.Add(symbol);
        }
    }

    private string MatchBindingNamedLikeFunction(string name, bool builtIn)
    {
        string where = builtIn ? "a built-in function" : "a function in this file";
        string shorter = name[..1];
        bool free = shorter != name && _scope.LookupInsideFunction(shorter) is null && _fileScope.Lookup(shorter) is null;
        string suggestion = free ? $", such as '{shorter}'" : string.Empty;
        return $"'{name}' is already the name of {where}, so a match binding cannot use it; a name means only one thing. Give the binding a different name{suggestion}.";
    }

    private void CheckStatements(SyntaxNode block)
    {
        Scope outer = _scope;
        SyntaxNode? outerBlock = _currentBlock;
        _scope = new Scope(ScopeKind.Block, outer);
        _currentBlock = block;
        foreach (SyntaxNode statement in TreeReader.Statements(block))
        {
            CheckStatement(statement);
        }

        ReportLinesThatNeverRun(block);
        _scope = outer;
        _currentBlock = outerBlock;
    }

    private void CheckStatement(SyntaxNode statement)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        ReportLeavingTask(statement);
        if (ReportLeavingBlock(statement))
        {
            return;
        }

        switch (statement.Kind)
        {
            case SyntaxKind.LetStatement:
                CheckBinding(statement, SymbolKind.LetValue);
                break;
            case SyntaxKind.VarStatement:
                CheckBinding(statement, SymbolKind.VarVariable);
                break;
            case SyntaxKind.AssignmentStatement:
                CheckAssignment(statement);
                break;
            case SyntaxKind.YieldStatement:
                CheckYield(statement);
                break;
            case SyntaxKind.ReturnStatement:
                if (!ReportReturnInPromise(statement))
                {
                    CheckReturn(statement);
                }

                break;
            case SyntaxKind.BreakStatement:
            case SyntaxKind.ContinueStatement:
                if (_body is { LoopDepth: 0 })
                {
                    Report(
                        DiagnosticCodes.OutsideLoop,
                        statement.Span,
                        $"'{TextOf(statement.FirstToken)}' can only be used inside a 'while' or 'for' loop.");
                }

                break;
            case SyntaxKind.AssertStatement:
                CheckCondition(TreeReader.FirstExpression(statement), "assert");
                break;
            case SyntaxKind.WhileStatement:
                CheckCondition(TreeReader.FirstExpression(statement), "while");
                CheckLoopPromises(statement, null, null);
                CheckLoopBody(TreeReader.Block(statement), null);
                break;
            case SyntaxKind.ForStatement:
                CheckFor(statement);
                break;
            case SyntaxKind.MutCallStatement:
                CheckMutCallStatement(statement);
                break;
            case SyntaxKind.ExpressionStatement:
                CheckExpressionStatement(statement);
                break;
            case SyntaxKind.CalcStatement:
                CheckCalc(statement);
                break;
            case SyntaxKind.HoleStatement:
                CheckHole(statement);
                break;
            case SyntaxKind.WithStatement:
                CheckWithStatement(statement);
                break;
            default:
                break;
        }
    }

    private void CheckExpressionStatement(SyntaxNode statement)
    {
        SyntaxNode? expression = TreeReader.FirstExpression(statement);
        if (expression is null || TreeReader.IsAlreadyReported(expression))
        {
            return;
        }

        if (expression.Kind == SyntaxKind.IfExpression)
        {
            CheckIfStatement(expression);
            if (statement == _finalStatementOfValueFunction && expression.ChildNode(SyntaxKind.ElseClause) is not null)
            {
                NoteReturnValueIf(expression);
            }

            return;
        }

        if (expression.Kind == SyntaxKind.MatchExpression)
        {
            CheckMatchStatement(statement, expression);
            return;
        }

        if (ThreadRules.ParallelTarget(expression) is { Kind: SyntaxKind.ParallelExpression } parallel)
        {
            CheckParallelStatement(expression, parallel);
            return;
        }

        SyntaxNode? outerStatementCall = _statementCall;
        _statementCall = TreeReader.Unwrap(expression);
        AgniType type = statement == _finalStatementOfValueFunction ? CheckExpression(expression, _body?.ReturnType) : CheckExpression(expression);
        _statementCall = outerStatementCall;
        if (type.Kind is TypeKind.Nothing or TypeKind.Error || statement == _finalStatementOfValueFunction)
        {
            return;
        }

        if (type.Kind == TypeKind.Result)
        {
            ReportIgnoredResult(statement, expression, type);
            return;
        }

        SyntaxNode inner = WithoutAwait(TreeReader.Unwrap(expression));
        var fixes = new List<SuggestedFix>();
        string message;
        if (ComparisonMeantAsAssignment(inner) is { } equals)
        {
            message = $"This line compares '{TextOf(inner.Children[0])}' with a value and throws the answer away. To give it a new value, write '=' instead of '=='.";
            fixes.Add(new SuggestedFix("Write '=' instead of '=='", [new TextEdit(Location(equals.Span), "=")], isMachineSafe: false));
        }
        else if (IsValueMeantToBeReturned(statement, type))
        {
            message = $"This line computes {WithArticle(type)}, the type '{_body!.Name}' gives back, and then throws it away. To give it back, write 'return' in front.";
            fixes.Add(new SuggestedFix("Give it back: write 'return' in front", [new TextEdit(Location(new TextSpan(statement.Span.Start, 0)), "return ")], isMachineSafe: false));
        }
        else
        {
            message = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? called)
                ? $"The result of '{called.Name}' ({type}) is not used. Store it with 'let', pass it on, or call a function that gives back Nothing."
                : $"This line computes a value ({type}) and then throws it away.";
            if (CanBeReturned(type))
            {
                message += " To give it back, write 'return' in front; to ignore it on purpose, write 'let _ = ' in front.";
                fixes.Add(new SuggestedFix("Give it back: write 'return' in front", [new TextEdit(Location(new TextSpan(statement.Span.Start, 0)), "return ")], isMachineSafe: false));
            }
            else
            {
                message += " To ignore it on purpose, write 'let _ = ' in front.";
            }
        }

        fixes.Add(new SuggestedFix("Ignore the result on purpose: write 'let _ = ' in front", [new TextEdit(Location(new TextSpan(statement.Span.Start, 0)), "let _ = ")], isMachineSafe: false));
        Report(DiagnosticCodes.UnusedResult, expression.Span, message, fixes: fixes);
    }

    private readonly HashSet<Diagnostic> _returnedBranchValues = new(ReferenceEqualityComparer.Instance);

    private void NoteReturnValueIf(SyntaxNode expression)
    {
        var unused = new List<Diagnostic>();
        foreach (SyntaxNode block in BranchBlocks(expression))
        {
            if (EndsWithReturn(block))
            {
                continue;
            }

            SyntaxNode? tail = TreeReader.LastStatement(block);
            if (tail is not { Kind: SyntaxKind.ExpressionStatement }
                || TreeReader.FirstExpression(tail) is not { } value || !CanBeReturned(TypeOfRecorded(value))
                || _diagnostics.LastOrDefault(d => d.Code == DiagnosticCodes.UnusedResult.Code && d.Location.Span == value.Span) is not { } error)
            {
                return;
            }

            unused.Add(error);
        }

        if (unused.Count > 0)
        {
            _returnedBranchValues.UnionWith(unused);
            _types[expression] = _body!.ReturnType;
        }
    }

    private SyntaxToken? ComparisonMeantAsAssignment(SyntaxNode inner)
    {
        if (inner.Kind != SyntaxKind.BinaryExpression || inner.Children.Count != 3
            || inner.Children[1] is not SyntaxToken { Kind: TokenKind.EqualEqual } equals
            || inner.Children[0] is not SyntaxNode { Kind: SyntaxKind.NameExpression } target)
        {
            return null;
        }

        return _symbols.TryGetValue(target, out Symbol? symbol) && symbol.Kind == SymbolKind.VarVariable ? equals : null;
    }

    private bool CanBeReturned(AgniType type) =>
        _body is { IsTest: false } body
        && !InBlock
        && !body.ReturnType.IsError
        && body.ReturnType.Kind != TypeKind.Nothing
        && type == body.ReturnType;

    private bool IsValueMeantToBeReturned(SyntaxNode statement, AgniType type) =>
        CanBeReturned(type)
        && _body is { } body
        && _currentBlock is { } block
        && block != TreeReader.Block(body.Declaration)
        && TreeReader.LastStatement(block) == statement;

    private void CheckBinding(SyntaxNode statement, SymbolKind kind)
    {
        if (statement.ChildNode(SyntaxKind.LetPattern) is { } names)
        {
            if (!_broken.Contains(statement))
            {
                CheckLetPattern(statement, names);
            }
            else
            {
                if (TreeReader.FirstExpression(statement) is { } brokenValue)
                {
                    CheckBrokenValue(brokenValue);
                }

                _scope.HasLostName = true;
            }

            return;
        }

        SyntaxToken? nameToken = TreeReader.NameToken(statement);
        SyntaxNode? typeReference = statement.ChildNode(SyntaxKind.TypeAnnotation)?.ChildNode(SyntaxKind.TypeReference);
        AgniType? declared = typeReference is null ? null : ResolveType(typeReference);
        bool nothingDeclared = false;
        if (typeReference is not null && declared == AgniType.Nothing)
        {
            ReportNothingAsValueType(typeReference, kind == SymbolKind.LetValue ? "A 'let' value" : "A 'var' variable");
            declared = AgniType.Error;
            nothingDeclared = true;
        }

        SyntaxNode? value = TreeReader.FirstExpression(statement);
        bool ignored = kind == SymbolKind.LetValue && (nameToken is null || nameToken.IsMissing)
            && TreeReader.FirstTokenOf(statement, TokenKind.Underscore) is not null;
        bool broken = _broken.Contains(statement);
        if (ignored && !broken && !nothingDeclared && value is { Kind: SyntaxKind.IfExpression } && IfAlwaysLeaves(value))
        {
            CheckIfStatement(value);
            ReportNothingIgnored(statement, value);
            return;
        }

        AgniType valueType = value is null ? AgniType.Error
            : broken ? CheckBrokenValue(value)
            : ignored || nothingDeclared ? CheckValueOrNothing(value, nothingDeclared ? null : declared)
            : value.Kind == SyntaxKind.ListExpression && declared?.Kind == TypeKind.List && typeReference is not null
                ? Record(value, IsBroken(value) ? AgniType.Error : CheckListLiteral(value, declared, typeReference))
                : CheckValue(value, declared);
        if (broken)
        {
            declared = AgniType.Error;
        }

        if (ignored && value is not null && valueType.Kind == TypeKind.Nothing && !nothingDeclared)
        {
            ReportNothingIgnored(statement, value);
            return;
        }

        if (declared is not null && value is not null)
        {
            ExpectType(declared, valueType, value, $"'{(nameToken is null ? "this value" : TextOf(nameToken))}' is declared as {ShownType(declared)}");
        }

        if (!broken && kind != SymbolKind.LetValue && TreeReader.FirstTokenOf(statement, TokenKind.Underscore) is { } underscore)
        {
            ReportUnderscoreAsVariable(underscore, TreeReader.FirstTokenOf(statement, TokenKind.VarKeyword));
        }

        if (nameToken is null || nameToken.IsMissing)
        {
            if (broken && !ignored)
            {
                _scope.HasLostName = true;
            }

            return;
        }

        if (!broken)
        {
            CheckNameStyle(
                nameToken,
                kind == SymbolKind.LetValue ? "a 'let' value" : "a 'var' variable",
                _currentBlock ?? statement,
                statement.Span.Start,
                safeToRename: true);
        }

        bool rangeVar = declared is null && kind == SymbolKind.VarVariable && valueType.Kind == TypeKind.Range;
        if (rangeVar && PlainVars.Contains(statement))
        {
            valueType = valueType.Plain;
            rangeVar = false;
        }

        var symbol = new LocalSymbol(TextOf(nameToken), kind, declared ?? valueType, statement, nameToken.Span);
        _symbols[statement] = symbol;
        DeclareLocal(symbol);
        if (rangeVar)
        {
            _rangeVars[symbol] = statement;
        }
    }

    private AgniType CheckBrokenValue(SyntaxNode value)
    {
        if (value.Kind is SyntaxKind.IfExpression or SyntaxKind.MatchExpression)
        {
            CheckValueOrNothing(value);
        }

        return Record(value, AgniType.Error);
    }

    private void CheckAssignment(SyntaxNode statement)
    {
        SyntaxNode? target = statement.ChildNodes().FirstOrDefault();
        SyntaxToken? op = statement.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Equal or TokenKind.PlusEqual
            or TokenKind.MinusEqual or TokenKind.StarEqual or TokenKind.SlashEqual or TokenKind.PercentEqual);
        SyntaxNode? value = statement.ChildNodes().Skip(1).FirstOrDefault(n => TreeReader.IsExpression(n.Kind));
        if (target is null || op is null)
        {
            return;
        }

        if (_broken.Contains(statement))
        {
            if (value is not null)
            {
                CheckBrokenValue(value);
            }

            return;
        }

        SyntaxNode place = TreeReader.Unwrap(target);
        if (place.Kind == SyntaxKind.FieldAccessExpression)
        {
            CheckFieldAssignment(place, op, value);
            return;
        }

        if (place.Kind is SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression)
        {
            ReportNotYetSupported(place.Span, "Changing a field or an element is");
            return;
        }

        if (place.Kind != SyntaxKind.NameExpression)
        {
            if (value is not null)
            {
                CheckValue(value);
            }

            return;
        }

        Symbol? symbol = place.ChildTokens().FirstOrDefault() is { IsMissing: false, Kind: TokenKind.Name } nameToken
            ? _scope.Lookup(TextOf(nameToken))
            : null;
        SyntaxNode? rangeVar = symbol is not null && _rangeVars.TryGetValue(symbol, out SyntaxNode? declaration) ? declaration : null;
        AgniType valueType = value is null ? AgniType.Error : CheckValue(value, op.Kind == TokenKind.Equal && rangeVar is null ? HintFor(place) : null);
        if (rangeVar is not null && value is not null && symbol is not null
            && (op.Kind != TokenKind.Equal || (!valueType.IsError && !RangeFits(symbol.Type, valueType) && !WrittenValueFor(symbol.Type, valueType, value))))
        {
            RangeVarsNotKept.Add(rangeVar);
        }
        else if (rangeVar is not null && value is not null && symbol is not null && !valueType.IsError && !RangeFits(symbol.Type, valueType))
        {
            _writtenKeeps[value] = rangeVar;
        }

        if (symbol is null)
        {
            CheckExpression(place);
            return;
        }

        _symbols[place] = symbol;
        AgniType targetType = Record(place, symbol is FunctionSymbol ? AgniType.Error : symbol.Type);
        if (ReportKeeperAssignedWhole(place, targetType) || ReportSequenceLoopChange(place, symbol) || ReportChangeFromInline(place, symbol))
        {
            return;
        }

        if (!IsChangeable(symbol))
        {
            ReportCannotChange(place, symbol);
            return;
        }

        if (value is null)
        {
            return;
        }

        if (op.Kind == TokenKind.Equal)
        {
            ExpectType(targetType, valueType, value, $"'{symbol.Name}' holds {ShownType(targetType)}");
            return;
        }

        AgniType result = CheckArithmetic(op, place, targetType, value, valueType);
        if (!result.IsError && result != targetType)
        {
            ExpectType(targetType, result, targetType.Kind == TypeKind.Range ? place : value, $"'{symbol.Name}' holds {ShownType(targetType)}");
        }
    }

    private void ReportCannotChange(SyntaxNode place, Symbol symbol)
    {
        if (ReportChangeFromInline(place, symbol) || ReportBlockHandleChanged(place, symbol))
        {
            return;
        }

        if (symbol.Kind == SymbolKind.Field && _body?.Owner is not null && TreeReader.Has(_body.Declaration, TokenKind.MutKeyword))
        {
            return;
        }

        if (symbol.Kind == SymbolKind.Field && _body is { Owner: not null } owner
            && _symbols.TryGetValue(owner.Declaration, out Symbol? member) && member is FunctionSymbol memberFunction)
        {
            ReportFieldChangedOutsideMutFn(place, symbol, owner, memberFunction);
            return;
        }

        if (symbol.Kind == SymbolKind.LetValue)
        {
            if (_letChanges.TryGetValue(symbol, out LetChanges? earlier))
            {
                earlier.Others.Add(place.Span);
                return;
            }

            _letsThatChange.Add(symbol);
        }

        string what = symbol.Kind switch
        {
            SymbolKind.LetValue => $"'{symbol.Name}' is declared with 'let', so it cannot be changed. Declare it with 'var' if it must change.",
            SymbolKind.Parameter => $"'{symbol.Name}' is a parameter, and parameters cannot be given a new value. Copy it into a 'var' first.",
            SymbolKind.LoopValue => $"'{symbol.Name}' is the value of a 'for' loop and cannot be changed. Use a 'var' declared before the loop.",
            SymbolKind.Field => $"'{symbol.Name}' is a field of the record. A record's own function reads its fields but cannot change them.",
            _ => $"'{symbol.Name}' is a function, not a variable, so it cannot be given a new value.",
        };
        var fixes = new List<SuggestedFix>();
        var related = new List<RelatedLocation>();
        if (symbol.Declaration is not null && symbol.Kind != SymbolKind.Function)
        {
            related.Add(Related(symbol.NameSpan, "declared here"));
        }

        if (symbol is { Kind: SymbolKind.LetValue, Declaration: { } letStatement }
            && TreeReader.FirstTokenOf(letStatement, TokenKind.LetKeyword) is { IsMissing: false } letKeyword)
        {
            fixes.Add(new SuggestedFix(
                $"Declare '{symbol.Name}' with 'var'",
                [new TextEdit(Location(letKeyword.Span), "var")],
                isMachineSafe: true));
        }

        Report(DiagnosticCodes.CannotChange, place.Span, what, related, fixes);
        if (symbol.Kind == SymbolKind.LetValue)
        {
            _letChanges[symbol] = new LetChanges(_diagnostics[^1]);
        }
    }

    private void ReportFieldChangedOutsideMutFn(SyntaxNode place, Symbol field, BodyContext owner, FunctionSymbol function)
    {
        if (!_functionsThatShouldBeMut.Add(function))
        {
            return;
        }

        var fixes = new List<SuggestedFix>();
        if (TreeReader.FirstTokenOf(owner.Declaration, TokenKind.FnKeyword) is { IsMissing: false } fnKeyword)
        {
            fixes.Add(new SuggestedFix(
                $"Make '{function.Name}' a 'mut fn'",
                [new TextEdit(Location(new TextSpan(fnKeyword.Span.Start, 0)), "mut ")],
                isMachineSafe: EveryCallIsMarkedMut(function.Name)));
        }

        Report(
            DiagnosticCodes.CannotChange,
            place.Span,
            $"'{field.Name}' is a field of the record. A record's own function reads its fields but cannot change them; a function that changes them is written 'mut fn {function.Name}'.",
            field.Declaration is null ? null : [Related(field, "declared here")],
            fixes);
    }

    private bool EveryCallIsMarkedMut(string name)
    {
        var marked = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode statement in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.MutCallStatement))
        {
            if (TreeReader.FirstExpression(statement) is { } expression)
            {
                marked.Add(TreeReader.Unwrap(expression));
            }
        }

        foreach (SyntaxNode call in _tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
        {
            SyntaxNode? callee = call.ChildNodes().FirstOrDefault();
            SyntaxToken? called = callee?.Kind switch
            {
                SyntaxKind.FieldAccessExpression => callee.ChildTokens().LastOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName),
                SyntaxKind.NameExpression => callee.ChildTokens().FirstOrDefault(),
                _ => null,
            };
            if (called is not null && string.Equals(TextOf(called), name, StringComparison.Ordinal) && !marked.Contains(call))
            {
                return false;
            }
        }

        return true;
    }

    private void CheckReturn(SyntaxNode statement)
    {
        if (_body is null)
        {
            return;
        }

        SyntaxNode? value = TreeReader.FirstExpression(statement);
        if (_body.IsSequence)
        {
            if (value is not null && !_broken.Contains(statement))
            {
                ReportSequence(
                    DiagnosticCodes.SequenceReturnValue, value.Span,
                    "A sequence function gives items with 'yield'. A bare 'return' ends the sequence.",
                    "Write 'yield' to give an item", statement.FirstToken.Span, "yield");
            }

            return;
        }

        AgniType expected = _body.ReturnType;
        if (value is null)
        {
            if (expected.Kind is not (TypeKind.Nothing or TypeKind.Error))
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    statement.Span,
                    $"Function '{_body.Name}' gives back {ShownType(expected)}, so 'return' needs a value of type {ShownType(expected)}.");
            }

            return;
        }

        AgniType actual = expected.Kind == TypeKind.Nothing ? CheckValueOrNothing(value) : CheckValue(value, expected);
        if (expected.Kind == TypeKind.Nothing)
        {
            if (actual.Kind == TypeKind.Nothing)
            {
                ReportReturnOfNothing(statement, value);
            }
            else if (actual.Kind != TypeKind.Error)
            {
                string owner = _body.IsTest ? "A test" : $"Function '{_body.Name}'";
                Report(
                    DiagnosticCodes.TypeMismatch,
                    value.Span,
                    $"{owner} gives nothing back (it has no '-> Type'), but this 'return' gives {WithArticle(actual)}.");
            }

            return;
        }

        ExpectType(expected, actual, value, $"Function '{_body.Name}' gives back {ShownType(expected)}");
    }

    private void ReportNothingIgnored(SyntaxNode statement, SyntaxNode value)
    {
        SyntaxNode inner = TreeReader.Unwrap(value);
        if (IsLemmaCall(inner))
        {
            return;
        }

        string what = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? called)
            ? $"'{called.Name}' gives nothing back"
            : "This gives nothing back (Nothing)";
        var removal = TextSpan.FromBounds(statement.Span.Start, value.Span.Start);
        bool noComment = !_file.Text.AsSpan(removal.Start, removal.Length).Contains(CommentStart, StringComparison.Ordinal);
        TextSpan underline = TreeReader.FirstTokenOf(statement, TokenKind.Equal) is { IsMissing: false } equal
            ? TextSpan.FromBounds(statement.Span.Start, equal.Span.End)
            : removal;
        Report(
            DiagnosticCodes.NothingToIgnore,
            underline,
            $"{what}, so there is no result to ignore with 'let _ = '. Call it on a line of its own.",
            fixes: [new SuggestedFix("Remove 'let _ = '", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: noComment)]);
    }

    private void ReportReturnOfNothing(SyntaxNode statement, SyntaxNode value)
    {
        SyntaxNode inner = TreeReader.Unwrap(value);
        if (IsLemmaCall(inner))
        {
            return;
        }

        string owner = _body is { IsTest: true } ? "This test" : $"Function '{_body?.Name}'";
        string what = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? called)
            ? $"'{called.Name}' gives nothing back either"
            : "this gives nothing back (Nothing)";
        string text = _file.Text;
        int lineStart = statement.Span.Start;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        string indent = text[lineStart..statement.Span.Start];
        bool startsLine = indent.All(c => c is ' ' or '\t');
        int lineEnd = text.IndexOf('\n', value.Span.End);
        string newLine = lineEnd > 0 && text[lineEnd - 1] == '\r' ? "\r\n" : "\n";
        string valueText = text.Substring(value.Span.Start, value.Span.Length);
        var fix = new SuggestedFix(
            "Call it on its own line, then write 'return'",
            [new TextEdit(Location(TextSpan.FromBounds(statement.Span.Start, value.Span.End)), $"{valueText}{newLine}{(startsLine ? indent : string.Empty)}return")],
            isMachineSafe: startsLine);
        Report(
            DiagnosticCodes.NoValueToUse,
            value.Span,
            $"{owner} gives nothing back, and {what}, so there is no answer for 'return' to hand back. Call it on a line of its own, then write 'return' on the next line.",
            fixes: [fix]);
    }

    private void CheckCondition(SyntaxNode? condition, string keyword)
    {
        if (condition is null)
        {
            return;
        }

        AgniType type = CheckValue(condition);
        if (!type.IsError && type != AgniType.Bool && !ReportUnhandledOperand(condition, type, $"The condition of '{keyword}'"))
        {
            Report(
                DiagnosticCodes.TypeMismatch,
                condition.Span,
                $"The condition of '{keyword}' must be a Bool (true or false); this is {type}.");
        }
    }

    private void CheckFor(SyntaxNode statement)
    {
        var syntax = new ForSyntax(statement);
        SyntaxToken? nameToken = syntax.Name.Kind == TokenKind.Name ? syntax.Name : null;
        LocalSymbol? second = null;
        SyntaxNode? source = TreeReader.FirstExpression(statement);
        AgniType itemType = AgniType.Error;
        bool overSequence = false;
        if (source is not null && IsBroken(source))
        {
            CheckExpression(source);
        }
        else if (source is not null)
        {
            SyntaxNode range = TreeReader.Unwrap(source);
            if (range.Kind == SyntaxKind.BinaryExpression && TreeReader.OperatorToken(range) is { Kind: TokenKind.DotDot })
            {
                foreach (SyntaxNode end in TreeReader.Expressions(range))
                {
                    AgniType endType = CheckValue(end);
                    ExpectType(AgniType.IntType, endType, end, "The ends of a range are Int");
                }

                _types[range] = AgniType.Error;
                itemType = AgniType.IntType;
                if (syntax.Pair is { } rangePair)
                {
                    Report(DiagnosticCodes.CannotLoopOver, source.Span, "A key/value loop requires a map.");
                    SyntaxToken secondName = (SyntaxToken)rangePair.Children[3];
                    second = new LocalSymbol(TextOf(secondName), SymbolKind.LoopValue, AgniType.Error, statement, secondName.Span);
                    _symbols[rangePair] = second;
                }
            }
            else
            {
                AgniType sourceType = CheckValue(source);
                overSequence = sourceType.Kind == TypeKind.Seq;
                if (syntax.Pair is { } pair)
                {
                    SyntaxToken secondName = (SyntaxToken)pair.Children[3];
                    if (sourceType.Kind != TypeKind.Map && !sourceType.IsError)
                    {
                        Report(DiagnosticCodes.CannotLoopOver, source.Span, "A key/value loop requires a map.");
                    }

                    itemType = sourceType.Kind == TypeKind.Map ? sourceType.Key! : AgniType.Error;
                    second = new LocalSymbol(TextOf(secondName), SymbolKind.LoopValue,
                        sourceType.Kind == TypeKind.Map ? sourceType.Element! : AgniType.Error, statement, secondName.Span);
                    _symbols[pair] = second;
                }
                else
                {
                    itemType = LoopItemType(source, sourceType);
                }
            }
        }

        if (nameToken is { IsMissing: false })
        {
            CheckNameStyle(nameToken, "a loop value", statement, statement.Span.Start, safeToRename: true);
        }

        LocalSymbol? loopValue = nameToken is { IsMissing: false }
            ? new LocalSymbol(TextOf(nameToken), SymbolKind.LoopValue, itemType, statement, nameToken.Span)
            : null;
        if (loopValue is not null)
        {
            _symbols[statement] = loopValue;
        }

        bool overRange = itemType == AgniType.IntType && source is not null && TreeReader.Unwrap(source) is { Kind: SyntaxKind.BinaryExpression } bounds
            && TreeReader.OperatorToken(bounds) is { Kind: TokenKind.DotDot };
        CheckLoopPromises(statement, overRange ? loopValue : null, overRange ? null : loopValue?.Name, overSequence);
        SyntaxNode? loopBody = TreeReader.Block(statement);
        bool brokenHeader = statement.ChildNodes().Any(n => n.Kind == SyntaxKind.SkippedTokens) && loopValue is null;
        if (overSequence && source is not null && TreeReader.Unwrap(source) is { Kind: SyntaxKind.NameExpression } name
            && _symbols.GetValueOrDefault(name) is { } sequence)
        {
            _sequenceLoopSources.Push((sequence, statement, source));
            CheckLoopBody(loopBody, loopValue, second, brokenHeader);
            _sequenceLoopSources.Pop();
        }
        else
        {
            CheckLoopBody(loopBody, loopValue, second, brokenHeader);
        }
        if (!overSequence && source is not null && !itemType.IsError)
        {
            NoteSnapshotLoop(statement, source, TreeReader.Block(statement));
        }
    }

    private AgniType LoopItemType(SyntaxNode source, AgniType sourceType)
    {
        if (sourceType.IsError || ReportUnhandledOperand(source, sourceType, "A 'for' loop"))
        {
            return AgniType.Error;
        }

        switch (sourceType.Kind)
        {
            case TypeKind.List:
            case TypeKind.Set:
            case TypeKind.Seq:
                return sourceType.Element!;
            case TypeKind.Map:
                ReportNotYetSupported(source.Span, "A 'for' loop over a map (how it names each key and value is not decided yet; loop over a list of the keys instead) is");
                return AgniType.Error;
            default:
                Report(
                    DiagnosticCodes.CannotLoopOver,
                    source.Span,
                    $"A 'for' loop goes through a range 'a..b', a list, a set or a sequence; this is {WithArticle(sourceType)}.");
                return AgniType.Error;
        }
    }

    private void CheckLoopBody(SyntaxNode? body, LocalSymbol? loopValue, LocalSymbol? second = null, bool hasLostName = false)
    {
        if (body is null || body.Kind != SyntaxKind.Block || _body is null)
        {
            return;
        }

        Scope outer = _scope;
        _scope = new Scope(ScopeKind.Block, outer) { HasLostName = hasLostName };
        if (loopValue is not null)
        {
            DeclareLocal(loopValue);
        }

        if (second is not null)
        {
            DeclareLocal(second);
        }

        _body.LoopDepth++;
        CheckStatements(body);
        _body.LoopDepth--;
        _scope = outer;
    }

    private void CheckIfStatement(SyntaxNode ifExpression)
    {
        foreach (SyntaxNode condition in Conditions(ifExpression))
        {
            CheckCondition(condition, "if");
        }

        foreach (SyntaxNode block in BranchBlocks(ifExpression))
        {
            if (block.Kind == SyntaxKind.Block)
            {
                CheckStatements(block);
            }
        }

        _types[ifExpression] = AgniType.Nothing;
    }

    private static IEnumerable<SyntaxNode> Conditions(SyntaxNode ifExpression)
    {
        if (TreeReader.FirstExpression(ifExpression) is { } first)
        {
            yield return first;
        }

        foreach (SyntaxNode clause in ifExpression.ChildNodes().Where(n => n.Kind == SyntaxKind.ElseIfClause))
        {
            if (TreeReader.FirstExpression(clause) is { } condition)
            {
                yield return condition;
            }
        }
    }

    private void CheckNameStyle(SyntaxToken nameToken, string what, SyntaxNode region, int from, bool safeToRename, SyntaxNode? parameter = null)
    {
        if (nameToken.IsMissing || nameToken.Kind is not (TokenKind.TypeName or TokenKind.Name))
        {
            return;
        }

        string name = TextOf(nameToken);
        bool badUnderscore = name != "_" && (name[0] == '_' || name[^1] == '_' || name.Contains("__", StringComparison.Ordinal));
        if (!badUnderscore && !name.Any(char.IsAsciiLetterUpper))
        {
            return;
        }

        string problem;
        string? renamed;
        if (badUnderscore)
        {
            problem = name[0] == '_'
                ? "starts with an underscore"
                : name[^1] == '_' ? "ends with an underscore" : "has two underscores in a row";
            renamed = NameSpelling.WithoutStrayUnderscores(name);
        }
        else
        {
            problem = char.IsAsciiLetterUpper(name[0])
                ? "starts with a capital letter. Capitalised names are kept for types"
                : "has a capital letter inside it. Capital letters are kept for types";
            renamed = NameSpelling.LowerCaseWithUnderscores(name);
        }

        string rule = badUnderscore
            ? "an underscore joins two words and is never at the start or the end"
            : "functions and values are written lower_case_with_underscores";
        string message = $"'{name}' is {what} but {problem}; {rule}.";
        SuggestedFix[]? fixes = null;
        if (renamed is not null)
        {
            message += $" Write '{renamed}'.";
            var edits = new List<TextEdit>();
            foreach (SyntaxToken token in region.DescendantTokens())
            {
                if (!token.IsMissing && (token.Kind is TokenKind.TypeName or TokenKind.Name) && token.Span.Start >= from
                    && string.Equals(TextOf(token), name, StringComparison.Ordinal))
                {
                    edits.Add(new TextEdit(Location(token.Span), renamed));
                }
            }

            bool free = !NameIsInUse(renamed) && !_unsupportedTypeNames.Contains(name);
            fixes = [new SuggestedFix($"Rename '{name}' to '{renamed}'", edits, isMachineSafe: safeToRename && free)];
        }

        Report(DiagnosticCodes.NameStyle, nameToken.Span, message, fixes: fixes);
        if (renamed is not null)
        {
            _styleRenames.Add((_diagnostics.Count - 1, nameToken));
        }

        if (parameter is not null && renamed is not null)
        {
            _parameterRenames.Add(new ParameterRename(_diagnostics.Count - 1, parameter, renamed));
        }
    }

    private void RenameBySymbol()
    {
        if (_styleRenames.Count == 0)
        {
            return;
        }

        var referencesByToken = new Dictionary<TextSpan, Symbol>();
        foreach ((SyntaxNode node, Symbol symbol) in _symbols)
        {
            if (node.Kind == SyntaxKind.NameExpression && node.ChildTokens().FirstOrDefault() is { IsMissing: false } token)
            {
                referencesByToken[token.Span] = symbol;
            }
        }

        foreach ((int index, SyntaxToken nameToken) in _styleRenames)
        {
            Symbol? declared = _symbols.Values.FirstOrDefault(s => s.Declaration is not null && s.NameSpan == nameToken.Span);
            Diagnostic old = _diagnostics[index];
            if (declared is null || old.Fixes.Count == 0)
            {
                continue;
            }

            SuggestedFix fix = old.Fixes[0];
            TextEdit[] edits = [.. fix.Edits.Where(e => e.Location.Span == nameToken.Span
                || (referencesByToken.TryGetValue(e.Location.Span, out Symbol? used) && ReferenceEquals(used, declared)))];
            _diagnostics[index] = new Diagnostic(
                old.Code,
                old.Severity,
                old.Message,
                old.Location,
                old.Related,
                [new SuggestedFix(fix.Title, edits, fix.IsMachineSafe)]);
        }
    }

    private void AddLabelRenames()
    {
        foreach (ParameterRename rename in _parameterRenames)
        {
            if (!_matchingLabels.TryGetValue(rename.Parameter, out List<SyntaxToken>? labels))
            {
                continue;
            }

            Diagnostic old = _diagnostics[rename.DiagnosticIndex];
            SuggestedFix fix = old.Fixes[0];
            TextEdit[] edits = [.. fix.Edits, .. labels.Select(l => new TextEdit(Location(l.Span), rename.Renamed))];
            _diagnostics[rename.DiagnosticIndex] = new Diagnostic(
                old.Code,
                old.Severity,
                old.Message,
                old.Location,
                old.Related,
                [new SuggestedFix(fix.Title, edits, fix.IsMachineSafe)]);
        }
    }

    private sealed record ParameterRename(int DiagnosticIndex, SyntaxNode Parameter, string Renamed);

    private bool NameIsInUse(string name)
    {
        if (_fileScope.Lookup(name) is not null)
        {
            return true;
        }

        foreach (SyntaxToken token in _tree.Root.DescendantTokens())
        {
            if (!token.IsMissing && token.Kind == TokenKind.Name && string.Equals(TextOf(token), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void ReportUnderscoreAsVariable(SyntaxToken nameToken, SyntaxToken? varKeyword)
    {
        SuggestedFix[]? fixes = varKeyword is { IsMissing: false }
            ? [new SuggestedFix("Write 'let _ = ' to ignore the value", [new TextEdit(Location(varKeyword.Span), "let")], isMachineSafe: true)]
            : null;
        Report(
            DiagnosticCodes.UnderscoreNotAName,
            nameToken.Span,
            "'_' cannot be a 'var' variable. '_' is not a name: it only ignores a result on purpose, as in 'let _ = save(file)'.",
            fixes: fixes);
    }
}
