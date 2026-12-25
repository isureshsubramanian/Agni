using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class OwnershipFlow
{
    private const int MaxLaps = 64;

    private readonly IReadOnlyDictionary<SyntaxNode, Symbol> _symbols;
    private readonly IReadOnlyDictionary<SyntaxNode, AgniType> _types;
    private readonly SourceFile _file;
    private readonly Action<DiagnosticCodeInfo, TextSpan, string, IReadOnlyList<RelatedLocation>?> _report;
    private readonly Stack<LoopExits> _loops = new();
    private readonly Stack<List<FlowState?>> _transactions = new();
    private readonly HashSet<Symbol> _reportedMoved = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Symbol> _reportedFrozen = new(ReferenceEqualityComparer.Instance);
    private readonly List<Place> _changing = [];
    private readonly HashSet<TextSpan> _taskHandOvers = [];
    private readonly HashSet<Symbol> _reportedTaskShares = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, List<(FlowState Before, FlowState? After)>> _silentLoops = new(ReferenceEqualityComparer.Instance);
    private int _silent;

    public OwnershipFlow(
        IReadOnlyDictionary<SyntaxNode, Symbol> symbols,
        IReadOnlyDictionary<SyntaxNode, AgniType> types,
        SourceFile file,
        Action<DiagnosticCodeInfo, TextSpan, string, IReadOnlyList<RelatedLocation>?> report)
    {
        _symbols = symbols;
        _types = types;
        _file = file;
        _report = report;
    }

    public void Run(SyntaxNode body) => Block(body, new FlowState());

    private FlowState? Block(SyntaxNode block, FlowState? state)
    {
        if (block.Kind != SyntaxKind.Block)
        {
            return state;
        }

        foreach (SyntaxNode statement in block.ChildNodes())
        {
            if (state is null)
            {
                return null;
            }

            state = Statement(statement, state);
        }

        return state;
    }

    private FlowState? Statement(SyntaxNode statement, FlowState? state)
    {
        if (state is null)
        {
            return null;
        }

        switch (statement.Kind)
        {
            case SyntaxKind.LetStatement:
            case SyntaxKind.VarStatement:
                state = Value(TreeReader.FirstExpression(statement), state);
                if (_symbols.TryGetValue(statement, out Symbol? declared))
                {
                    state?.Forget(declared);
                }

                if (statement.ChildNode(SyntaxKind.LetPattern) is { } pattern)
                {
                    state?.ForgetDeclaredIn(pattern.Span);
                }

                return state;
            case SyntaxKind.AssignmentStatement:
                return Assignment(statement, state);
            case SyntaxKind.ReturnStatement:
                Value(TreeReader.FirstExpression(statement), state);
                return null;
            case SyntaxKind.BreakStatement:
                if (_loops.Count > 0)
                {
                    _loops.Peek().Breaks.Add(state);
                }

                return null;
            case SyntaxKind.ContinueStatement:
                if (_loops.Count > 0)
                {
                    _loops.Peek().Continues.Add(state);
                }

                return null;
            case SyntaxKind.WhileStatement:
                return Loop(statement, TreeReader.FirstExpression(statement), null, TreeReader.Block(statement), state);
            case SyntaxKind.ForStatement:
                state = Value(TreeReader.FirstExpression(statement), state);
                Symbol? item = _symbols.TryGetValue(statement, out Symbol? loopValue) ? loopValue : null;
                return Loop(statement, null, item, TreeReader.Block(statement), state);
            case SyntaxKind.AssertStatement:
            case SyntaxKind.MutCallStatement:
            case SyntaxKind.ExpressionStatement:
                return Value(TreeReader.FirstExpression(statement), state);
            case SyntaxKind.WithStatement:
                return Visit(statement, state);
            default:
                return state;
        }
    }

    private FlowState? Visit(SyntaxNode visit, FlowState state)
    {
        FlowState? current = state;
        foreach (SyntaxNode target in TreeReader.Expressions(visit))
        {
            current = Value(target, current);
        }

        return current is not null && TreeReader.Block(visit) is { } body ? Block(body, current) : current;
    }

    private FlowState? Assignment(SyntaxNode statement, FlowState state)
    {
        SyntaxNode? target = statement.ChildNodes().FirstOrDefault();
        SyntaxToken? op = statement.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Equal or TokenKind.PlusEqual
            or TokenKind.MinusEqual or TokenKind.StarEqual or TokenKind.SlashEqual or TokenKind.PercentEqual);
        SyntaxNode? value = statement.ChildNodes().Skip(1).FirstOrDefault(n => TreeReader.IsExpression(n.Kind));
        if (target is null || op is null)
        {
            return Value(value, state);
        }

        SyntaxNode place = TreeReader.Unwrap(target);
        if (place.Kind == SyntaxKind.NameExpression && LocalOf(place) is { } symbol)
        {
            if (op.Kind == TokenKind.Equal)
            {
                FlowState? after = WhileChanging(new Place(symbol, place, [], Replaced: true), value, state);
                if (after is not null)
                {
                    CheckChange(symbol, [], place.Span, after);
                    after.Moved.Remove(symbol);
                }

                return after;
            }

            Use(place, state);
            CheckChange(symbol, [], place.Span, state);
            return WhileChanging(new Place(symbol, place, []), value, state);
        }

        FlowState? result = place.Kind == SyntaxKind.FieldAccessExpression && PlaceOf(place) is { } assigned
            ? WhileChanging(assigned, value, state)
            : Value(value, state);
        if (result is not null && place.Kind == SyntaxKind.FieldAccessExpression && PlaceOf(place) is { } changed)
        {
            Use(changed.RootNode, result);
            CheckChange(changed.Root, changed.Path, changed.RootNode.Span, result);
        }

        return result;
    }

    private FlowState? WhileChanging(Place place, SyntaxNode? value, FlowState state)
    {
        _changing.Add(place);
        try
        {
            return Value(value, state);
        }
        finally
        {
            _changing.RemoveAt(_changing.Count - 1);
        }
    }

    private FlowState? Value(SyntaxNode? expression, FlowState? state)
    {
        if (expression is null || state is null)
        {
            return state;
        }

        switch (expression.Kind)
        {
            case SyntaxKind.NameExpression:
                Use(expression, state);
                return state;
            case SyntaxKind.BinaryExpression when TreeReader.OperatorToken(expression) is { Kind: TokenKind.AndKeyword or TokenKind.OrKeyword }:
            {
                SyntaxNode[] sides = [.. TreeReader.Expressions(expression)];
                FlowState? left = Value(sides.ElementAtOrDefault(0), state);
                FlowState? right = Value(sides.ElementAtOrDefault(1), left?.Copy());
                return FlowState.Join([left, right]);
            }

            case SyntaxKind.UnaryExpression:
            {
                FlowState? after = Value(TreeReader.FirstExpression(expression), state);
                if (after is not null && expression.ChildTokens().FirstOrDefault() is { Kind: TokenKind.FrozenKeyword }
                    && TreeReader.FirstExpression(expression) is { } operand
                    && PlaceOf(operand) is { } frozen)
                {
                    after.Frozen.TryAdd(new FrozenPlace(frozen.Root, string.Join('.', frozen.Path)), expression.Span);
                }

                return after;
            }

            case SyntaxKind.CallExpression:
                return Call(expression, state);
            case SyntaxKind.ParallelExpression:
                return Parallel(expression, state);
            case SyntaxKind.ParallelForExpression:
            {
                var loop = new ParallelForSyntax(expression);
                FlowState? afterSource = Value(TreeReader.IsExpression(loop.Source.Kind) ? loop.Source : null, state);
                Symbol? item = _symbols.TryGetValue(expression, out Symbol? loopValue) ? loopValue : null;
                return Loop(expression, null, item, loop.Body, afterSource);
            }

            case SyntaxKind.IfExpression:
                return If(expression, state);
            case SyntaxKind.MatchExpression:
                return Match(expression, state);
            case SyntaxKind.WithExpression:
                return Visit(expression, state);
            case SyntaxKind.TransactionExpression:
                return Transaction(expression, state);
            case SyntaxKind.TryExpression:
                return Try(expression, state);
            case SyntaxKind.FunctionExpression:
                foreach (SyntaxNode name in expression.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression))
                {
                    Use(name, state);
                }

                return state;
            case SyntaxKind.TextExpression:
                foreach (SyntaxNode hole in expression.ChildNodes().Where(n => n.Kind == SyntaxKind.TextHole))
                {
                    state = Value(TreeReader.FirstExpression(hole), state);
                }

                return state;
            default:
                foreach (SyntaxNode part in TreeReader.Expressions(expression))
                {
                    state = Value(part, state);
                }

                return state;
        }
    }

    private FlowState? Transaction(SyntaxNode transaction, FlowState state)
    {
        var syntax = new TransactionSyntax(transaction);
        var failures = new List<FlowState?>();
        FlowState? before = Value(syntax.Database, state);
        failures.Add(before?.Copy());
        _transactions.Push(failures);
        FlowState? end = Block(syntax.Body, before);
        _transactions.Pop();
        return FlowState.Join([end, .. failures]);
    }

    private FlowState? Try(SyntaxNode expression, FlowState state)
    {
        SyntaxNode? operand = TreeReader.FirstExpression(expression);
        FlowState? after = Value(operand, state);
        if (_transactions.TryPeek(out List<FlowState?>? failures)
            && operand is not null && _types.TryGetValue(operand, out AgniType? type)
            && FileChecker.IsTransactionFailure(type) && _symbols.GetValueOrDefault(expression) is not CaseSymbol)
        {
            failures.Add(after?.Copy());
        }

        return after;
    }

    private FlowState? Call(SyntaxNode call, FlowState state)
    {
        int outer = _changing.Count;
        try
        {
            return CallInside(call, state, outer);
        }
        finally
        {
            _changing.RemoveRange(outer, _changing.Count - outer);
        }
    }

    private FlowState? CallInside(SyntaxNode call, FlowState state, int outer)
    {
        SyntaxNode? callee = call.ChildNodes().FirstOrDefault();
        FunctionSymbol? function = _symbols.TryGetValue(call, out Symbol? found) ? found as FunctionSymbol : null;
        var changes = new List<Place>();
        FlowState? current = state;
        if (callee is { Kind: SyntaxKind.NameExpression })
        {
            Use(callee, state);
        }

        if (callee is { Kind: SyntaxKind.NameExpression } && function is { ChangesOwner: true } && current is not null)
        {
            foreach (FrozenPlace frozenField in current.Frozen.Keys.Where(k => k.Root is FieldSymbol).ToList())
            {
                CheckChange(frozenField.Root, [], callee.Span, current, $"'mut {function.Name}()' changes every field of this record.");
            }
        }

        if (callee is { Kind: SyntaxKind.FieldAccessExpression })
        {
            SyntaxNode? receiver = TreeReader.FirstExpression(callee);
            current = Value(receiver, current);
            if (current is not null && receiver is not null && function is { ChangesOwner: true } && PlaceOf(receiver) is { } place)
            {
                CheckChange(place.Root, place.Path, receiver.Span, current);
                CheckInsideChange(place, receiver.Span, outer);
                changes.Add(place);
                _changing.Add(place);
            }
        }

        SyntaxNode[] arguments = [.. call.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes().Where(n => n.Kind == SyntaxKind.Argument) ?? []];
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = new ArgumentSyntax(arguments[i]);
            SyntaxNode value = argument.Value;
            current = Value(value, current);
            if (current is null)
            {
                return null;
            }

            ParameterMarker marker = MarkerOf(argument, function, i);
            if (marker == ParameterMarker.Mut && PlaceOf(value) is { } changed)
            {
                CheckOverlap(changes, changed, value.Span);
                CheckInsideChange(changed, value.Span, outer);
                CheckChange(changed.Root, changed.Path, value.Span, current);
                changes.Add(changed);
                _changing.Add(changed);
            }
            else if (marker == ParameterMarker.Owned && TreeReader.Unwrap(value) is { Kind: SyntaxKind.NameExpression } name && LocalOf(name) is { } handed)
            {
                CheckOverlap(changes, new Place(handed, name, []), value.Span);
                CheckInsideChange(new Place(handed, name, []), value.Span, outer, handOver: true);
                current.Moved.TryAdd(handed, arguments[i].Span);
            }
        }

        if (current is not null)
        {
            foreach (Place changed in changes)
            {
                CheckChange(changed.Root, changed.Path, changed.RootNode.Span, current);
            }
        }

        return current;
    }

    private FlowState Parallel(SyntaxNode block, FlowState state)
    {
        SyntaxNode[] items = [.. new ParallelSyntax(block).Items];
        var results = new List<FlowState?>();
        var handed = new List<List<Symbol>>();
        foreach (SyntaxNode item in items)
        {
            FlowState after = Value(item, state.Copy()) ?? state.Copy();
            results.Add(after);
            handed.Add([.. after.Moved.Keys.Where(symbol => !state.Moved.ContainsKey(symbol))]);
        }

        for (int i = 0; i < items.Length; i++)
        {
            foreach (Symbol symbol in handed[i])
            {
                for (int j = 0; j < items.Length; j++)
                {
                    if (j != i && FirstMention(items[j], symbol) is { } other)
                    {
                        ReportTaskShare(symbol, other, results[i]!.Moved[symbol]);
                        break;
                    }
                }
            }
        }

        FlowState joined = FlowState.Join(results) ?? state.Copy();
        TextSpan keyword = block.ChildTokens().First().Span;
        _taskHandOvers.Add(keyword);
        foreach (Symbol symbol in handed.SelectMany(list => list))
        {
            joined.Moved[symbol] = keyword;
        }

        return joined;
    }

    private SyntaxNode? FirstMention(SyntaxNode item, Symbol symbol) =>
        item.DescendantNodesAndSelf().FirstOrDefault(node => node.Kind == SyntaxKind.NameExpression
            && _symbols.TryGetValue(node, out Symbol? found) && ReferenceEquals(found, symbol));

    private void ReportTaskShare(Symbol symbol, SyntaxNode at, TextSpan handedOver)
    {
        if (_silent > 0 || !_reportedTaskShares.Add(symbol))
        {
            return;
        }

        _report(
            DiagnosticCodes.OwnedInTwoTasks,
            at.Span,
            $"'{symbol.Name}' is handed over with 'owned' to another item of this 'parallel' block on line {LineOf(handedOver)}, so this item cannot use it: the two tasks run at the same time. Hand it to one item only, or give the other item a copy.",
            [new RelatedLocation(new SourceLocation(_file, handedOver), "handed over here")]);
    }

    private static ParameterMarker MarkerOf(ArgumentSyntax argument, FunctionSymbol? function, int index)
    {
        if (function is null || index >= function.Parameters.Count || argument.Marker is not { IsMissing: false } marker)
        {
            return ParameterMarker.None;
        }

        ParameterMarker written = marker.Kind == TokenKind.MutKeyword ? ParameterMarker.Mut : ParameterMarker.Owned;
        return written == function.Parameters[index].Marker ? written : ParameterMarker.None;
    }

    private FlowState? If(SyntaxNode ifExpression, FlowState state)
    {
        var results = new List<FlowState?>();
        FlowState? current = Value(TreeReader.FirstExpression(ifExpression), state);
        if (ifExpression.ChildNode(SyntaxKind.Block) is { } thenBlock)
        {
            results.Add(Block(thenBlock, current?.Copy()));
        }

        bool hasElse = false;
        foreach (SyntaxNode clause in ifExpression.ChildNodes().Where(n => n.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause))
        {
            if (clause.Kind == SyntaxKind.ElseIfClause)
            {
                current = Value(TreeReader.FirstExpression(clause), current);
            }
            else
            {
                hasElse = true;
            }

            if (TreeReader.Block(clause) is { } block)
            {
                results.Add(Block(block, current?.Copy()));
            }
        }

        if (!hasElse)
        {
            results.Add(current);
        }

        return FlowState.Join(results);
    }

    private FlowState? Match(SyntaxNode match, FlowState state)
    {
        FlowState? current = Value(TreeReader.FirstExpression(match), state);
        SyntaxNode[] arms = [.. match.ChildNode(SyntaxKind.MatchBody)?.ChildNodes().Where(n => n.Kind == SyntaxKind.MatchArm) ?? []];
        if (arms.Length == 0 || current is null)
        {
            return current;
        }

        var results = new List<FlowState?>();
        foreach (SyntaxNode arm in arms)
        {
            FlowState lap = current.Copy();
            if (arm.Children[0] is SyntaxNode pattern)
            {
                foreach (SyntaxNode bound in pattern.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.Pattern))
                {
                    if (_symbols.TryGetValue(bound, out Symbol? symbol))
                    {
                        lap.Forget(symbol);
                    }
                }
            }

            results.Add(arm.Children[^1] is SyntaxNode body
                ? body.Kind == SyntaxKind.Block ? Block(body, lap) : Statement(body, lap)
                : lap);
        }

        return FlowState.Join(results);
    }

    private FlowState? Loop(SyntaxNode loop, SyntaxNode? condition, Symbol? item, SyntaxNode? body, FlowState? state)
    {
        if (state is null)
        {
            return null;
        }

        if (_silent == 0)
        {
            return Settle(condition, item, body, state);
        }

        if (!_silentLoops.TryGetValue(loop, out List<(FlowState Before, FlowState? After)>? known))
        {
            known = [];
            _silentLoops.Add(loop, known);
        }

        foreach ((FlowState before, FlowState? after) in known)
        {
            if (before.Matches(state))
            {
                return after?.Copy();
            }
        }

        FlowState entry = state.Copy();
        FlowState? settled = Settle(condition, item, body, state);
        known.Add((entry, settled?.Copy()));
        return settled;
    }

    private FlowState? Settle(SyntaxNode? condition, Symbol? item, SyntaxNode? body, FlowState state)
    {
        FlowState head = state;
        _silent++;
        for (int lap = 0; lap < MaxLaps; lap++)
        {
            LapResult trial = Lap(condition, item, body, head.Copy());
            FlowState next = FlowState.Join([head, trial.Back]) ?? head;
            if (next.SameAs(head))
            {
                break;
            }

            head = next;
        }

        _silent--;
        LapResult final = Lap(condition, item, body, head.Copy());
        return FlowState.Join([final.Exit, .. final.Breaks]);
    }

    public int Laps { get; private set; }

    private LapResult Lap(SyntaxNode? condition, Symbol? item, SyntaxNode? body, FlowState head)
    {
        Laps++;
        var exits = new LoopExits();
        _loops.Push(exits);
        FlowState? afterCondition = Value(condition, head);
        FlowState? inside = afterCondition?.Copy();
        if (item is not null)
        {
            inside?.Forget(item);
        }

        FlowState? end = body is null ? inside : Block(body, inside);
        _loops.Pop();
        return new LapResult(afterCondition, FlowState.Join([end, .. exits.Continues]), exits.Breaks);
    }

    private Symbol? LocalOf(SyntaxNode name) =>
        _symbols.TryGetValue(name, out Symbol? symbol) && symbol is LocalSymbol or ParameterSymbol or FieldSymbol ? symbol : null;

    private Place? PlaceOf(SyntaxNode value)
    {
        SyntaxNode node = TreeReader.Unwrap(value);
        var path = new List<string>();
        while (node.Kind == SyntaxKind.FieldAccessExpression)
        {
            if (!_symbols.TryGetValue(node, out Symbol? field) || field is not FieldSymbol || TreeReader.FirstExpression(node) is not { } target)
            {
                return null;
            }

            path.Insert(0, field.Name);
            node = TreeReader.Unwrap(target);
        }

        return node.Kind == SyntaxKind.NameExpression && LocalOf(node) is { } root ? new Place(root, node, path) : null;
    }

    private void Use(SyntaxNode name, FlowState state)
    {
        if (LocalOf(name) is not { } symbol || !state.Moved.TryGetValue(symbol, out TextSpan handedOver) || _silent > 0 || !_reportedMoved.Add(symbol))
        {
            return;
        }

        string message = _taskHandOvers.Contains(handedOver)
            ? $"'{symbol.Name}' was handed over with 'owned' to a task of the 'parallel' block on line {LineOf(handedOver)}, so it can no longer be used here. Use it before the block, or pass the task a copy."
            : $"'{symbol.Name}' was handed over with 'owned' on line {LineOf(handedOver)}, so it can no longer be used here. Use it before that line, or pass it without 'owned' if the function does not need to keep it.";
        _report(
            DiagnosticCodes.UsedAfterHandedOver,
            name.Span,
            message,
            [new RelatedLocation(new SourceLocation(_file, handedOver), "handed over here")]);
    }

    private void CheckChange(Symbol symbol, IReadOnlyList<string> path, TextSpan at, FlowState state, string? through = null)
    {
        if (_silent > 0 || state.FrozenOverlapping(symbol, path) is not { } frozen || !_reportedFrozen.Add(symbol))
        {
            return;
        }

        string name = frozen.Key.Path.Length == 0 ? symbol.Name : symbol.Name + "." + frozen.Key.Path;
        string written = string.Join('.', [symbol.Name, .. path]);
        string changed = through is not null
            ? " " + through
            : written.Length < name.Length ? $" Changing '{written}' would change it too." : string.Empty;

        _report(
            DiagnosticCodes.ChangedAfterFrozen,
            at,
            $"'{name}' was given up for change with 'frozen' on line {LineOf(frozen.Value)}, so it can be read but no longer changed here.{changed} Make the change before that line, or change a copy held in a new 'var'.",
            [new RelatedLocation(new SourceLocation(_file, frozen.Value), "made frozen here")]);
    }

    private void CheckInsideChange(Place place, TextSpan at, int outer, bool handOver = false)
    {
        if (_silent > 0)
        {
            return;
        }

        foreach (Place enclosing in _changing.Take(outer))
        {
            if (!ReferenceEquals(enclosing.Root, place.Root) || !enclosing.Overlaps(place) || (handOver && enclosing.Replaced))
            {
                continue;
            }

            string outerText = string.Join('.', [enclosing.Root.Name, .. enclosing.Path]);
            string doing = handOver ? "hand over" : "change";
            _report(
                DiagnosticCodes.TwoChangesAtOnce,
                at,
                $"'{outerText}' is already being changed here, so this call inside it cannot also {doing} '{string.Join('.', [place.Root.Name, .. place.Path])}': one change would undo or hide the other. Make the calls on separate lines, one after the other.",
                [new RelatedLocation(new SourceLocation(_file, enclosing.RootNode.Span), "the change this call is inside")]);
            return;
        }
    }

    private void CheckOverlap(List<Place> changes, Place place, TextSpan at)
    {
        if (_silent > 0)
        {
            return;
        }

        foreach (Place earlier in changes)
        {
            if (!ReferenceEquals(earlier.Root, place.Root) || !earlier.Overlaps(place))
            {
                continue;
            }

            string earlierText = string.Join('.', [earlier.Root.Name, .. earlier.Path]);
            _report(
                DiagnosticCodes.TwoChangesAtOnce,
                at,
                $"This call already changes '{earlierText}', so it cannot also change or take over '{string.Join('.', [place.Root.Name, .. place.Path])}': the two would overlap. Pass it once, or make two calls one after the other.",
                [new RelatedLocation(new SourceLocation(_file, earlier.RootNode.Span), "the first change in this call")]);
            return;
        }
    }

    private string LineOf(TextSpan span) =>
        _file.GetPosition(span.Start).Line.ToString(CultureInfo.InvariantCulture);

    private sealed record LapResult(FlowState? Exit, FlowState? Back, List<FlowState?> Breaks);

    private sealed class LoopExits
    {
        public List<FlowState?> Breaks { get; } = [];

        public List<FlowState?> Continues { get; } = [];
    }

    private sealed record Place(Symbol Root, SyntaxNode RootNode, IReadOnlyList<string> Path, bool Replaced = false)
    {
        public bool Overlaps(Place other)
        {
            int shared = Math.Min(Path.Count, other.Path.Count);
            for (int i = 0; i < shared; i++)
            {
                if (!string.Equals(Path[i], other.Path[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private sealed record FrozenPlace(Symbol Root, string Path)
    {
        public bool Overlaps(IReadOnlyList<string> path)
        {
            string[] frozen = Path.Length == 0 ? [] : Path.Split('.');
            int shared = Math.Min(frozen.Length, path.Count);
            for (int i = 0; i < shared; i++)
            {
                if (!string.Equals(frozen[i], path[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private sealed class FlowState
    {
        public Dictionary<Symbol, TextSpan> Moved { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<FrozenPlace, TextSpan> Frozen { get; } = [];

        public FlowState Copy()
        {
            var copy = new FlowState();
            foreach (KeyValuePair<Symbol, TextSpan> pair in Moved)
            {
                copy.Moved.Add(pair.Key, pair.Value);
            }

            foreach (KeyValuePair<FrozenPlace, TextSpan> pair in Frozen)
            {
                copy.Frozen.Add(pair.Key, pair.Value);
            }

            return copy;
        }

        public void Forget(Symbol symbol)
        {
            Moved.Remove(symbol);
            foreach (FrozenPlace place in Frozen.Keys.Where(k => ReferenceEquals(k.Root, symbol)).ToList())
            {
                Frozen.Remove(place);
            }
        }

        public void ForgetDeclaredIn(TextSpan span)
        {
            foreach (Symbol symbol in Moved.Keys.Where(k => k.NameSpan.Start >= span.Start && k.NameSpan.End <= span.End).ToList())
            {
                Forget(symbol);
            }

            foreach (FrozenPlace place in Frozen.Keys.Where(k => k.Root.NameSpan.Start >= span.Start && k.Root.NameSpan.End <= span.End).ToList())
            {
                Frozen.Remove(place);
            }
        }

        public KeyValuePair<FrozenPlace, TextSpan>? FrozenOverlapping(Symbol symbol, IReadOnlyList<string> path)
        {
            foreach (KeyValuePair<FrozenPlace, TextSpan> pair in Frozen)
            {
                if (ReferenceEquals(pair.Key.Root, symbol) && pair.Key.Overlaps(path))
                {
                    return pair;
                }
            }

            return null;
        }

        public bool SameAs(FlowState other) =>
            Moved.Count == other.Moved.Count && Frozen.Count == other.Frozen.Count
            && Moved.Keys.All(other.Moved.ContainsKey) && Frozen.Keys.All(other.Frozen.ContainsKey);

        public bool Matches(FlowState other) =>
            Moved.SequenceEqual(other.Moved) && Frozen.SequenceEqual(other.Frozen);

        public static FlowState? Join(IEnumerable<FlowState?> states)
        {
            FlowState? joined = null;
            foreach (FlowState? state in states)
            {
                if (state is null)
                {
                    continue;
                }

                joined ??= new FlowState();
                foreach (KeyValuePair<Symbol, TextSpan> pair in state.Moved)
                {
                    joined.Moved.TryAdd(pair.Key, pair.Value);
                }

                foreach (KeyValuePair<FrozenPlace, TextSpan> pair in state.Frozen)
                {
                    joined.Frozen.TryAdd(pair.Key, pair.Value);
                }
            }

            return joined;
        }
    }
}
