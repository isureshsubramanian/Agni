using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<SyntaxNode> _awaitedParallel = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _parallelItemCalls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, IReadOnlyList<AgniType>> _parallelItemTypes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, IReadOnlyList<Symbol?>> _letPatternSymbols = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<ParallelTask> _parallelTasks = new();
    private SyntaxNode? _parallelBoundTarget;
    private SyntaxNode? _parallelStatementTarget;

    private bool InParallelTask => _parallelTasks.Count > 0 && _parallelTasks.Peek().InlineDepth == _inlineFunctions.Count;

    private AgniType CheckAwaitedParallel(SyntaxToken op, SyntaxNode operand, SyntaxNode target)
    {
        _awaitedParallel.Add(target);
        AgniType type = CheckValueOrNothing(operand);
        if (_inlineFunctions.Count > 0)
        {
            ReportNotYetSupported(op.Span, "Waiting with 'await' inside an inline function (whether a function value can wait is not decided yet) is");
        }
        else if (_body is { IsAsync: false } context)
        {
            SuggestedFix? fix = MakeAsyncEdit(context) is { } edit
                ? new SuggestedFix($"Mark '{context.Name}' as 'async'", [edit], isMachineSafe: false)
                : null;
            Report(
                DiagnosticCodes.AwaitOutsideAsync,
                op.Span,
                $"'await parallel' waits for every item of the block, and only an 'async' function can wait; '{context.Name}' is not 'async'. Write 'async fn {context.Name}'; its callers then need 'await' too.",
                fixes: fix is null ? null : [fix]);
        }

        return type;
    }

    private AgniType CheckAwaitInsideTask(SyntaxNode expression, SyntaxToken op, SyntaxNode operand)
    {
        ParallelTask task = _parallelTasks.Peek();
        SyntaxNode target = TreeReader.Unwrap(operand);
        if (target.Kind == SyntaxKind.CallExpression)
        {
            _awaitedCalls.Add(target);
        }
        else if (ThreadRules.IsParallel(target))
        {
            _awaitedParallel.Add(target);
        }

        AgniType type = CheckValueOrNothing(operand);
        bool wholeItem = task.Item is not null && ReferenceEquals(TreeReader.Unwrap(task.Item), expression);
        bool asyncCall = target.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(target, out Symbol? called) && called is FunctionSymbol { IsAsync: true };
        if (wholeItem && asyncCall)
        {
            var removal = TextSpan.FromBounds(op.Span.Start, operand.Span.Start);
            Report(
                DiagnosticCodes.WaitingInsideTask,
                op.Span,
                "Each item of a 'parallel' block is a task of its own, and the block waits for all of them, so an item that calls an 'async' function is written without 'await', as in 'await parallel { load(a), load(b) }'. Remove 'await'.",
                fixes: [new SuggestedFix("Remove 'await'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: true)]);
        }
        else
        {
            Report(
                DiagnosticCodes.WaitingInsideTask,
                op.Span,
                "No waiting inside an item of a 'parallel' block: each item is a task of its own, and the block already waits for every item. Make the waited call an item of its own, or wait for it before the block.");
        }

        return type;
    }

    private bool ReportAsyncCallInsideTask(SyntaxNode call, FunctionSymbol function)
    {
        if (_parallelItemCalls.Contains(call))
        {
            return true;
        }

        if (!InParallelTask)
        {
            return false;
        }

        Report(
            DiagnosticCodes.WaitingInsideTask,
            call.Span,
            $"'{function.Name}' is an 'async' function, and inside an item of a 'parallel' block only the item itself may be such a call: the block waits for it. Make '{TextOf(call)}' an item of its own, or wait for it before the block.",
            AsyncDeclaredAt(function));
        return true;
    }

    private void ReportTryInsideTask(SyntaxNode expression)
    {
        if (!InParallelTask)
        {
            return;
        }

        SyntaxToken question = expression.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Question) ?? expression.LastToken;
        Report(
            DiagnosticCodes.LeavingInsideTask,
            question.Span,
            "'?' inside an item of a 'parallel' block would leave the function from inside a task. Let the item give the whole Result or Option, take the results apart after the block, and use '?' there.");
    }

    private void ReportLeavingTask(SyntaxNode statement)
    {
        if (!InParallelTask || _body is null)
        {
            return;
        }

        ParallelTask task = _parallelTasks.Peek();
        string? word = statement.Kind switch
        {
            SyntaxKind.ReturnStatement => "return",
            SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement when _body.LoopDepth == task.LoopDepth && task.LoopDepth > 0 => TextOf(statement.FirstToken),
            _ => null,
        };
        if (word is null)
        {
            return;
        }

        string leaves = word == "return" ? "the function" : "the loop around the block";
        Report(
            DiagnosticCodes.LeavingInsideTask,
            statement.FirstToken.Span,
            $"'{word}' inside an item of a 'parallel' block would leave {leaves} from inside a task. Let the item give its value, and decide after the block.");
    }

    private AgniType CheckParallel(SyntaxNode node)
    {
        SyntaxToken keyword = node.ChildTokens().First();
        if (!_awaitedParallel.Contains(node))
        {
            ReportParallelWithoutAwait(keyword);
        }

        SyntaxNode[] items = [.. new ParallelSyntax(node).Items];
        if (items.Length < 2 && !HasSyntaxErrors(node))
        {
            string message = items.Length == 0
                ? "This 'parallel' block has no items. Write two or more expressions separated by commas, as in 'await parallel { total(xs), count(xs) }'."
                : $"This 'parallel' block has one item, so nothing runs alongside it. Call it directly instead: '{TextOf(items[0])}'.";
            Report(DiagnosticCodes.ParallelNeedsTwoItems, keyword.Span, message);
        }

        var types = new List<AgniType>();
        foreach (SyntaxNode item in items)
        {
            if (TreeReader.Unwrap(item) is { Kind: SyntaxKind.CallExpression } call)
            {
                _parallelItemCalls.Add(call);
            }

            _parallelTasks.Push(new ParallelTask(item, _inlineFunctions.Count, _body?.LoopDepth ?? 0));
            types.Add(TreeReader.IsAlreadyReported(item) ? AgniType.Error : CheckValueOrNothing(item));
            _parallelTasks.Pop();
        }

        CheckTaskCaptures(node, [.. items.Select(item => (item, item.Span))]);
        _parallelItemTypes[node] = types;
        if (types.Any(type => type.IsError))
        {
            return AgniType.Error;
        }

        if (types.All(type => type.Kind == TypeKind.Nothing)
            || ReferenceEquals(node, _parallelBoundTarget) || ReferenceEquals(node, _parallelStatementTarget))
        {
            return AgniType.Nothing;
        }

        Report(
            DiagnosticCodes.ParallelResultsNotTakenApart,
            keyword.Span,
            $"Items of this 'parallel' block give values, one result per item, so the block cannot be used as one value. Name the results with 'let ({string.Join(", ", items.Select((_, i) => "r" + (i + 1).ToString(CultureInfo.InvariantCulture)))}) = await parallel {{ ... }}', writing '_' for a result that is not needed.");
        return AgniType.Error;
    }

    private AgniType CheckParallelFor(SyntaxNode node)
    {
        SyntaxToken keyword = node.ChildTokens().First();
        if (!_awaitedParallel.Contains(node))
        {
            ReportParallelWithoutAwait(keyword);
        }

        var syntax = new ParallelForSyntax(node);
        SyntaxNode source = syntax.Source;
        AgniType itemType = AgniType.Error;
        if (TreeReader.IsExpression(source.Kind))
        {
            AgniType sourceType = CheckValue(source);
            RecordGenericRule(source, sourceType, GenericTypeRule.ParallelCapture);
            if (CollectionTypes.ContainsForeignObject(sourceType))
            {
                Report(DiagnosticCodes.ForeignObjectInParallel, source.Span, "A parallel loop cannot receive opaque .NET objects from its source.");
            }
            else if (sourceType.Kind == TypeKind.Seq)
            {
                Report(DiagnosticCodes.CannotLoopOver, source.Span, "A 'parallel for' goes through the items of a list or a set; this is a sequence. Collect it into a list first.");
            }
            else if (CollectionTypes.ContainsSequence(sourceType))
            {
                Report(DiagnosticCodes.ForeignObjectInParallel, source.Span, "A parallel loop cannot receive sequences from its source: two items can hold the same sequence, and each would run its body again on the same values. Collect them with '.to_list()' first.");
            }
            else
            {
                RecordParallelInterfaceUse(source, sourceType);
                itemType = LoopItemType(source, sourceType);
            }
        }

        SyntaxToken nameToken = syntax.Name;
        LocalSymbol? loopValue = null;
        if (!nameToken.IsMissing && nameToken.Kind == TokenKind.Name)
        {
            CheckNameStyle(nameToken, "a loop value", node, node.Span.Start, safeToRename: true);
            loopValue = new LocalSymbol(TextOf(nameToken), SymbolKind.LoopValue, itemType, node, nameToken.Span);
            _symbols[node] = loopValue;
        }

        SyntaxNode body = syntax.Body;
        if (body.Kind != SyntaxKind.Block || _body is null)
        {
            return AgniType.Error;
        }

        SyntaxNode? lastValue = TreeReader.LastStatement(body) is { Kind: SyntaxKind.ExpressionStatement } last ? TreeReader.FirstExpression(last) : null;
        if (lastValue is not null && TreeReader.Unwrap(lastValue) is { Kind: SyntaxKind.CallExpression } call)
        {
            _parallelItemCalls.Add(call);
        }

        Scope outer = _scope;
        _scope = new Scope(ScopeKind.Block, outer);
        if (loopValue is not null)
        {
            DeclareLocal(loopValue);
        }

        _parallelTasks.Push(new ParallelTask(lastValue, _inlineFunctions.Count, _body.LoopDepth));
        (AgniType? type, SyntaxNode? _) = CheckValueBlock(body, null);
        _parallelTasks.Pop();
        _scope = outer;
        CheckTaskCaptures(node, [(body, node.Span)]);
        if (type is null || type.IsError || itemType.IsError)
        {
            return AgniType.Error;
        }

        return type.Kind == TypeKind.Nothing ? AgniType.Nothing : CollectionTypes.ListOf(type);
    }

    private void ReportParallelWithoutAwait(SyntaxToken keyword) =>
        Report(
            DiagnosticCodes.ParallelWithoutAwait,
            keyword.Span,
            "A 'parallel' block starts its items at once and waits for all of them, so it is written right after 'await': 'await parallel { ... }'.",
            fixes: [new SuggestedFix("Write 'await' in front of 'parallel'", [new TextEdit(Location(new TextSpan(keyword.Span.Start, 0)), "await ")], isMachineSafe: true)]);

    private void CheckTaskCaptures(SyntaxNode block, IReadOnlyList<(SyntaxNode Root, TextSpan Inside)> tasks)
    {
        var reported = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        var reads = new Dictionary<Symbol, List<SyntaxNode>>(ReferenceEqualityComparer.Instance);
        foreach ((SyntaxNode root, TextSpan inside) in tasks)
        {
            SyntaxNode? structUse = null;
            foreach (SyntaxNode node in ThreadRules.TaskNodes(root))
            {
                if (_types.TryGetValue(node, out AgniType? type))
                {
                    RecordGenericRule(node, type, GenericTypeRule.ParallelStruct);
                    if (structUse is null && CollectionTypes.ContainsForeignStruct(type))
                    {
                        structUse = node;
                    }
                }
            }
            if (structUse is not null)
            {
                Report(DiagnosticCodes.ForeignObjectInParallel, structUse.Span, "Parallel work cannot use an opaque .NET value.");
            }

            CheckTaskOwnerCalls(block, root, reported);
            Dictionary<SyntaxNode, TaskUse> uses = ThreadRules.Uses(root);
            foreach (SyntaxNode name in ThreadRules.TaskNodes(root).Where(n => n.Kind == SyntaxKind.NameExpression))
            {
                if (!_symbols.TryGetValue(name, out Symbol? symbol) || symbol is not (LocalSymbol or ParameterSymbol or FieldSymbol)
                    || ThreadRules.Inside(inside, symbol.NameSpan) || reported.Contains(symbol))
                {
                    continue;
                }

                RecordGenericRule(block, symbol.Type, GenericTypeRule.ParallelCapture);
                if (CollectionTypes.ContainsForeignObject(symbol.Type))
                {
                    if (structUse is null || !CollectionTypes.ContainsForeignStruct(symbol.Type))
                    {
                        Report(DiagnosticCodes.ForeignObjectInParallel, name.Span, $"Parallel work cannot capture the opaque .NET object in '{symbol.Name}'.");
                    }

                    reported.Add(symbol);
                    continue;
                }

                if (CollectionTypes.ContainsSequence(symbol.Type))
                {
                    Report(DiagnosticCodes.ForeignObjectInParallel, name.Span, $"Parallel work cannot share the sequence in '{symbol.Name}': each task would run its body again, on the same values. Collect it into a list before the parallel block with '.to_list()'.");
                    reported.Add(symbol);
                    continue;
                }

                RecordParallelInterfaceUse(block, symbol.Type);
                TaskUse use = uses.GetValueOrDefault(name, TaskUse.Read);
                if (symbol.Kind == SymbolKind.VarVariable)
                {
                    if (use == TaskUse.Changed)
                    {
                        reported.Add(symbol);
                        reads.Remove(symbol);
                        ReportTasksShareChangeable(name, symbol, $"'{symbol.Name}' is a 'var' of the function around this 'parallel' block, and a task may not change it.");
                    }
                    else if (use == TaskUse.Read)
                    {
                        if (!reads.TryGetValue(symbol, out List<SyntaxNode>? list))
                        {
                            reads[symbol] = list = [];
                        }

                        list.Add(name);
                    }
                }
                else if (symbol is ParameterSymbol { Marker: ParameterMarker.Owned or ParameterMarker.Mut } parameter)
                {
                    reported.Add(symbol);
                    string marker = parameter.Marker == ParameterMarker.Owned ? "owned" : "mut";
                    ReportTasksShareChangeable(name, symbol, $"'{symbol.Name}' is an '{marker}' parameter of the function around this 'parallel' block, so it can change, and a task may not use it.");
                }
                else if (symbol is FieldSymbol && IsChangeable(symbol))
                {
                    reported.Add(symbol);
                    ReportTasksShareChangeable(name, symbol, $"'{symbol.Name}' is a field this 'mut fn' may change, and a task may not use it.");
                }
            }
        }

        foreach ((Symbol symbol, List<SyntaxNode> names) in reads)
        {
            ReportTaskReadsVar(block, symbol, names);
        }
    }

    private void CheckTaskOwnerCalls(SyntaxNode block, SyntaxNode root, HashSet<Symbol> reported)
    {
        if (_body?.Owner is not { IsKeeper: false } owner)
        {
            return;
        }

        foreach (SyntaxNode call in ThreadRules.TaskNodes(root).Where(n => n.Kind == SyntaxKind.CallExpression
            && new CallSyntax(n).Callee.Kind == SyntaxKind.NameExpression))
        {
            if (!_symbols.TryGetValue(call, out Symbol? symbol) || symbol is not FunctionSymbol function
                || !owner.Members.Any(m => ReferenceEquals(m.Function, function)) || !reported.Add(function))
            {
                continue;
            }

            if (InMutFunction)
            {
                ReportTasksShareChangeable(call, function, $"'{function.Name}' reads the fields of the record, which this 'mut fn' may change, and a task may not use them.");
                continue;
            }

            foreach (FieldSymbol field in owner.Cases.SelectMany(static c => c.Fields))
            {
                RecordGenericRule(block, field.Type, GenericTypeRule.ParallelCapture);
                RecordParallelInterfaceUse(block, field.Type);
                if (CollectionTypes.ContainsForeignObject(field.Type) && reported.Add(field))
                {
                    Report(DiagnosticCodes.ForeignObjectInParallel, call.Span, $"Parallel work cannot capture the opaque .NET object in '{field.Name}'.");
                }
            }
        }
    }

    private void ReportTasksShareChangeable(SyntaxNode at, Symbol symbol, string what) =>
        Report(
            DiagnosticCodes.TasksShareChangeable,
            at.Span,
            what + " Two tasks could change the same value at once; put it in a keeper, or let the item give back what it works out.",
            RelatedTo(symbol, "declared here"));

    private void ReportTaskReadsVar(SyntaxNode block, Symbol symbol, List<SyntaxNode> names)
    {
        string snapshot = _scope.Lookup("snapshot") is null ? "snapshot" : symbol.Name + "_snapshot";
        var edits = new List<TextEdit>();
        if (EnclosingStatement(block) is { } statement && LineIndent(statement) is { } indent)
        {
            edits.Add(new TextEdit(Location(new TextSpan(statement.Span.Start, 0)), $"let {snapshot} = {symbol.Name}\n{indent}"));
            edits.AddRange(names.Select(name => new TextEdit(Location(name.Span), snapshot)));
        }

        Report(
            DiagnosticCodes.TaskReadsVar,
            names[0].Span,
            $"'{symbol.Name}' is a 'var', and a task may only use frozen values or values handed over with 'owned'; write 'let {snapshot} = {symbol.Name}' first, before the block, and use '{snapshot}' in the item.",
            RelatedTo(symbol, "declared here"),
            edits.Count == 0 ? null : [new SuggestedFix($"Copy '{symbol.Name}' into 'let {snapshot}' before the block", edits, isMachineSafe: false)]);
    }

    private SyntaxNode? EnclosingStatement(SyntaxNode node) =>
        _currentBlock is null
            ? null
            : TreeReader.Statements(_currentBlock).FirstOrDefault(statement => ThreadRules.Inside(statement.Span, node.Span));

    private string? LineIndent(SyntaxNode statement)
    {
        string text = _file.Text;
        int start = statement.Span.Start;
        int lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] is not ('\n' or '\r'))
        {
            lineStart--;
        }

        string indent = text[lineStart..start];
        return indent.All(c => c is ' ' or '\t') ? indent : null;
    }

    private void CheckLetPattern(SyntaxNode statement, SyntaxNode names)
    {
        SyntaxNode? value = TreeReader.FirstExpression(statement);
        SyntaxNode? target = ThreadRules.ParallelTarget(value);
        IReadOnlyList<SyntaxToken> parts = new LetPatternSyntax(names).Parts;
        IReadOnlyList<AgniType>? types = null;
        if (value is not null && target is { Kind: SyntaxKind.ParallelExpression })
        {
            SyntaxNode? outer = _parallelBoundTarget;
            _parallelBoundTarget = target;
            CheckValueOrNothing(value);
            _parallelBoundTarget = outer;
            types = _parallelItemTypes.GetValueOrDefault(target);
            if (types is not null && types.Count >= 2 && types.Count != parts.Count && !HasSyntaxErrors(statement))
            {
                Report(
                    DiagnosticCodes.LetPatternCountMismatch,
                    names.Span,
                    $"This 'parallel' block has {Count(types.Count, "item")}, so 'let (...)' needs one name or '_' for each, in the same order; it has {Count(parts.Count, "name")}.");
                types = null;
            }
        }
        else if (value is not null)
        {
            string message = target is { Kind: SyntaxKind.ParallelForExpression }
                ? "'await parallel for' gives one List with a result for each item, so it is named with a single 'let', as in 'let totals = await parallel for x in xs { ... }'."
                : "'let (...)' takes apart only the results of 'await parallel { ... }', one name or '_' per item. Name this value with a single 'let'.";
            Report(DiagnosticCodes.LetPatternOnlyForParallel, names.Span, message);
            CheckValueOrNothing(value);
        }

        var symbols = new List<Symbol?>();
        for (int i = 0; i < parts.Count; i++)
        {
            SyntaxToken part = parts[i];
            if (part.Kind == TokenKind.Underscore)
            {
                symbols.Add(null);
                continue;
            }

            AgniType type = types is not null && i < types.Count ? types[i] : AgniType.Error;
            if (type.Kind == TypeKind.Nothing)
            {
                Report(
                    DiagnosticCodes.NoValueToUse,
                    part.Span,
                    $"Item {(i + 1).ToString(CultureInfo.InvariantCulture)} of the 'parallel' block gives nothing back, so there is no result to name here. Write '_' in its place.",
                    fixes: [new SuggestedFix("Write '_' in its place", [new TextEdit(Location(part.Span), "_")], isMachineSafe: false)]);
                type = AgniType.Error;
            }

            CheckNameStyle(part, "a 'let' value", _currentBlock ?? statement, statement.Span.Start, safeToRename: true);
            var symbol = new LocalSymbol(TextOf(part), SymbolKind.LetValue, type, statement, part.Span);
            DeclareLocal(symbol);
            symbols.Add(symbol);
        }

        _letPatternSymbols[statement] = symbols;
    }

    private static string Count(int count, string word) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + word + (count == 1 ? string.Empty : "s");

    private void CheckParallelStatement(SyntaxNode expression, SyntaxNode block)
    {
        SyntaxNode? outer = _parallelStatementTarget;
        _parallelStatementTarget = block;
        CheckExpression(expression);
        _parallelStatementTarget = outer;
        if (!_parallelItemTypes.TryGetValue(block, out IReadOnlyList<AgniType>? types)
            || types.Any(type => type.IsError) || types.All(type => type.Kind == TypeKind.Nothing))
        {
            return;
        }

        string pattern = "let (" + string.Join(", ", types.Select(_ => "_")) + ") = ";
        Report(
            DiagnosticCodes.UnusedResult,
            expression.Span,
            "Items of this 'parallel' block give values, and this line throws them away. Name the results with 'let (a, b) = await parallel { ... }', one name or '_' per item; to ignore them on purpose, write '" + pattern.TrimEnd() + "' in front.",
            fixes: [new SuggestedFix("Ignore the results on purpose: write '" + pattern.TrimEnd() + "' in front", [new TextEdit(Location(new TextSpan(expression.Span.Start, 0)), pattern)], isMachineSafe: false)]);
    }

    private sealed record ParallelTask(SyntaxNode? Item, int InlineDepth, int LoopDepth);
}
