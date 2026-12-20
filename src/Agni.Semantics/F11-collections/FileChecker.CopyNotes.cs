using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void NoteCollectionCopies(SyntaxNode body)
    {
        var parents = new Dictionary<SyntaxNode, SyntaxNode>(ReferenceEqualityComparer.Instance);
        var order = new List<SyntaxNode>();
        Walk(body, parents, order);
        var events = new List<CopyEvent>();
        foreach (SyntaxNode node in order)
        {
            Collect(node, parents, events);
        }

        var changedPlaces = new HashSet<SyntaxNode>(
            events.Where(static e => e.Kind == CopyEventKind.Change && e.Place is not null).Select(static e => e.Place!),
            ReferenceEqualityComparer.Instance);
        var byNode = new Dictionary<SyntaxNode, CopyEvent>(ReferenceEqualityComparer.Instance);
        foreach (CopyEvent change in events.Where(e => e.Kind != CopyEventKind.Share || !changedPlaces.Contains(e.Node)))
        {
            byNode.Add(change.Node, change);
        }

        FollowCopies(body, [], byNode, loop: null, report: true);
    }

    private bool FollowCopies(
        SyntaxNode node, Dictionary<Symbol, CopyEvent> shared, Dictionary<SyntaxNode, CopyEvent> events, CopyLoop? loop, bool report)
    {
        switch (node.Kind)
        {
            case SyntaxKind.IfExpression:
            {
                SyntaxNode[] parts = [.. node.ChildNodes()];
                if (parts.Length < 2 || !FollowCopies(parts[0], shared, events, loop, report))
                {
                    return false;
                }

                var joined = new Dictionary<Symbol, CopyEvent>();
                bool fallsThrough = CopyBranch(parts[1], shared, joined, events, loop, report);
                foreach (SyntaxNode clause in parts.Skip(2))
                {
                    if (clause.Kind == SyntaxKind.ElseIfClause && TreeReader.FirstExpression(clause) is { } condition
                        && !FollowCopies(condition, shared, events, loop, report))
                    {
                        return FinishCopies(shared, joined, fallsThrough);
                    }

                    if (clause.ChildNode(SyntaxKind.Block) is { } block)
                    {
                        fallsThrough |= CopyBranch(block, shared, joined, events, loop, report);
                    }

                    if (clause.Kind == SyntaxKind.ElseClause)
                    {
                        return FinishCopies(shared, joined, fallsThrough);
                    }
                }

                JoinCopies(joined, shared);
                return FinishCopies(shared, joined, true);
            }

            case SyntaxKind.MatchBody:
            {
                var joined = new Dictionary<Symbol, CopyEvent>();
                bool fallsThrough = false;
                foreach (SyntaxNode arm in node.ChildNodes().Where(static child => child.Kind == SyntaxKind.MatchArm))
                {
                    fallsThrough |= CopyBranch(arm, shared, joined, events, loop, report);
                }

                return FinishCopies(shared, joined, fallsThrough);
            }

            case SyntaxKind.ForStatement or SyntaxKind.WhileStatement when node.ChildNode(SyntaxKind.Block) is { } body:
                FollowCopyLoop(node, body, shared, events, report);
                return true;
            case SyntaxKind.BreakStatement when loop is not null:
                JoinCopies(loop.Exits, shared);
                return false;
            case SyntaxKind.ContinueStatement when loop is not null:
                JoinCopies(loop.Back, shared);
                return false;
            case SyntaxKind.FunctionExpression:
                foreach (SyntaxNode child in node.DescendantNodesAndSelf())
                {
                    if (events.GetValueOrDefault(child) is { Kind: CopyEventKind.Share, Symbol: { } symbol } capture
                        && _captures.TryGetValue(node, out IReadOnlyList<Symbol>? captures) && captures.Contains(symbol))
                    {
                        shared[symbol] = capture;
                    }
                }

                if (report && node.ChildNode(SyntaxKind.Block) is { } functionBody)
                {
                    FollowCopies(functionBody, new Dictionary<Symbol, CopyEvent>(shared), events, loop: null, report: true);
                }

                return true;
            case SyntaxKind.BinaryExpression when new BinarySyntax(node).Operator.Kind is TokenKind.AndKeyword or TokenKind.OrKeyword:
            {
                SyntaxNode[] operands = [.. TreeReader.Expressions(node)];
                if (operands.Length == 2)
                {
                    if (!FollowCopies(operands[0], shared, events, loop, report))
                    {
                        return false;
                    }

                    var right = new Dictionary<Symbol, CopyEvent>(shared);
                    if (FollowCopies(operands[1], right, events, loop, report))
                    {
                        JoinCopies(shared, right);
                    }
                }

                return true;
            }

            default:
                break;
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            if (!FollowCopies(child, shared, events, loop, report))
            {
                return false;
            }
        }

        if (events.TryGetValue(node, out CopyEvent? change))
        {
            ApplyCopyEvent(change, shared, report);
        }

        return node.Kind != SyntaxKind.ReturnStatement;
    }

    private bool CopyBranch(SyntaxNode branch, Dictionary<Symbol, CopyEvent> input, Dictionary<Symbol, CopyEvent> joined,
        Dictionary<SyntaxNode, CopyEvent> events, CopyLoop? loop, bool report)
    {
        var state = new Dictionary<Symbol, CopyEvent>(input);
        bool fallsThrough = FollowCopies(branch, state, events, loop, report);
        if (fallsThrough)
        {
            JoinCopies(joined, state);
        }

        return fallsThrough;
    }

    private void FollowCopyLoop(SyntaxNode node, SyntaxNode body, Dictionary<Symbol, CopyEvent> shared,
        Dictionary<SyntaxNode, CopyEvent> events, bool report)
    {
        if (node.Kind == SyntaxKind.ForStatement && TreeReader.FirstExpression(node) is { } source)
        {
            FollowCopies(source, shared, events, loop: null, report);
        }

        var header = new Dictionary<Symbol, CopyEvent>(shared);
        CopyLoop pass;
        do
        {
            pass = CopyIteration(reportNotes: false);
        }
        while (JoinCopies(header, pass.Back));

        if (report)
        {
            pass = CopyIteration(reportNotes: true);
        }

        FinishCopies(shared, pass.Exits, true);

        CopyLoop CopyIteration(bool reportNotes)
        {
            var state = new Dictionary<Symbol, CopyEvent>(header);
            var iteration = new CopyLoop();
            foreach (SyntaxNode child in node.ChildNodes())
            {
                if (ReferenceEquals(child, body))
                {
                    break;
                }

                if (node.Kind == SyntaxKind.ForStatement && child.Kind != SyntaxKind.LoopPromise)
                {
                    continue;
                }

                FollowCopies(child, state, events, iteration, reportNotes);
            }

            JoinCopies(iteration.Exits, state);
            if (FollowCopies(body, state, events, iteration, reportNotes))
            {
                JoinCopies(iteration.Back, state);
            }

            return iteration;
        }
    }

    private static bool FinishCopies(Dictionary<Symbol, CopyEvent> state, Dictionary<Symbol, CopyEvent> joined, bool fallsThrough)
    {
        state.Clear();
        JoinCopies(state, joined);
        return fallsThrough;
    }

    private static bool JoinCopies(Dictionary<Symbol, CopyEvent> state, Dictionary<Symbol, CopyEvent> incoming)
    {
        bool changed = false;
        foreach ((Symbol symbol, CopyEvent origin) in incoming)
        {
            if (!state.TryGetValue(symbol, out CopyEvent? prior) || origin.Node.Span.Start > prior.Node.Span.Start)
            {
                state[symbol] = origin;
                changed = true;
            }
        }

        return changed;
    }

    private void ApplyCopyEvent(CopyEvent change, Dictionary<Symbol, CopyEvent> shared, bool report)
    {
        if (change.Symbol is not { } symbol)
        {
            if (report)
            {
                NoteCopy(change, null);
            }

            return;
        }

        switch (change.Kind)
        {
            case CopyEventKind.Alias or CopyEventKind.Share:
                shared[symbol] = change;
                break;
            case CopyEventKind.Fresh:
                shared.Remove(symbol);
                break;
            case CopyEventKind.Change:
                if (shared.Remove(symbol, out CopyEvent? origin) && report)
                {
                    NoteCopy(change, origin);
                }

                break;
            default:
                break;
        }
    }

    private sealed class CopyLoop
    {
        public Dictionary<Symbol, CopyEvent> Back { get; } = [];

        public Dictionary<Symbol, CopyEvent> Exits { get; } = [];
    }

    private static void Walk(SyntaxNode node, Dictionary<SyntaxNode, SyntaxNode> parents, List<SyntaxNode> order)
    {
        order.Add(node);
        foreach (SyntaxNode child in node.ChildNodes())
        {
            parents[child] = node;
            Walk(child, parents, order);
        }
    }

    private void Collect(SyntaxNode node, Dictionary<SyntaxNode, SyntaxNode> parents, List<CopyEvent> events)
    {
        switch (node.Kind)
        {
            case SyntaxKind.LetStatement or SyntaxKind.VarStatement when _symbols.GetValueOrDefault(node) is LocalSymbol local && local.Type.IsCollection:
                events.Add(new CopyEvent(AliasKind(TreeReader.FirstExpression(node)), local, node));
                break;
            case SyntaxKind.AssignmentStatement:
                SyntaxNode[] sides = [.. TreeReader.Expressions(node)];
                if (sides.Length == 2 && TreeReader.Unwrap(sides[0]) is { Kind: SyntaxKind.NameExpression } target
                    && _symbols.GetValueOrDefault(target) is { Type.IsCollection: true } assigned
                    && TreeReader.OperatorToken(node) is { Kind: TokenKind.Equal })
                {
                    events.Add(new CopyEvent(AliasKind(sides[1]), assigned, node));
                }

                break;
            case SyntaxKind.CallExpression when _symbols.GetValueOrDefault(node) is FunctionSymbol { ChangesOwner: true, Collection: not CollectionOperation.None }
                && TreeReader.FirstExpression(node) is { Kind: SyntaxKind.FieldAccessExpression } callee
                && TreeReader.FirstExpression(callee) is { } receiver:
                SyntaxNode place = TreeReader.Unwrap(receiver);
                Symbol? changed = place.Kind == SyntaxKind.NameExpression ? _symbols.GetValueOrDefault(place) : null;
                events.Add(new CopyEvent(CopyEventKind.Change, changed is FieldSymbol ? null : changed, node) { Place = place });
                break;
            case SyntaxKind.NameExpression when _symbols.GetValueOrDefault(node) is { Type.IsCollection: true } read and (LocalSymbol or ParameterSymbol)
                && Shares(node, read, parents):
                events.Add(new CopyEvent(CopyEventKind.Share, read, node));
                break;
            default:
                break;
        }
    }

    private CopyEventKind AliasKind(SyntaxNode? value)
    {
        if (value is null)
        {
            return CopyEventKind.Fresh;
        }

        SyntaxNode inner = TreeReader.Unwrap(value);
        bool alias = inner.Kind switch
        {
            SyntaxKind.NameExpression => _symbols.GetValueOrDefault(inner) is LocalSymbol or ParameterSymbol or FieldSymbol,
            SyntaxKind.FieldAccessExpression => _symbols.GetValueOrDefault(inner) is FieldSymbol,
            SyntaxKind.IndexExpression => _types.GetValueOrDefault(inner) is { } type && !ReferenceEquals(type, _types.GetValueOrDefault(TreeReader.FirstExpression(inner)!)),
            _ => false,
        };
        return alias ? CopyEventKind.Alias : CopyEventKind.Fresh;
    }

    private bool Shares(SyntaxNode read, Symbol symbol, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        switch (PromiseUseOf(read, parents))
        {
            case PromiseUse.ProofOnly:
                return false;
            case PromiseUse.Checked:
                return SharesInPromise(read, parents);
            default:
                break;
        }

        for (SyntaxNode? outer = parents.GetValueOrDefault(read); outer is not null; outer = parents.GetValueOrDefault(outer))
        {
            if (outer.Kind == SyntaxKind.FunctionExpression && _captures.TryGetValue(outer, out IReadOnlyList<Symbol>? captured) && captured.Contains(symbol))
            {
                return true;
            }
        }

        SyntaxNode child = read;
        SyntaxNode? parent = parents.GetValueOrDefault(read);
        while (parent is { Kind: SyntaxKind.ParenthesizedExpression })
        {
            child = parent;
            parent = parents.GetValueOrDefault(parent);
        }

        switch (parent?.Kind)
        {
            case SyntaxKind.IndexExpression when ReferenceEquals(TreeReader.FirstExpression(parent), child):
                return false;
            case SyntaxKind.FieldAccessExpression when ReferenceEquals(TreeReader.FirstExpression(parent), child):
                SyntaxNode? call = parents.GetValueOrDefault(parent);
                bool isLength = _symbols.GetValueOrDefault(parent) is not FieldSymbol && call?.Kind != SyntaxKind.CallExpression;
                return !isLength && !(call is not null && _symbols.GetValueOrDefault(call) is FunctionSymbol { Collection: not CollectionOperation.None });
            case SyntaxKind.ReturnStatement:
                return symbol is ParameterSymbol;
            case SyntaxKind.ForStatement when ReferenceEquals(TreeReader.FirstExpression(parent), child):
                return _snapshotLoops.Contains(parent);
            case SyntaxKind.TextHole:
                return false;
            case SyntaxKind.BinaryExpression when IsEquality(parent):
                return false;
            case SyntaxKind.Argument:
                return SharesAsArgument(parent, parents);
            default:
                return true;
        }
    }

    private PromiseUse PromiseUseOf(SyntaxNode read, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        PromiseUse use = PromiseUse.None;
        for (SyntaxNode? outer = parents.GetValueOrDefault(read); outer is not null; outer = parents.GetValueOrDefault(outer))
        {
            switch (outer.Kind)
            {
                case SyntaxKind.OldExpression or SyntaxKind.CalcStatement:
                    return PromiseUse.ProofOnly;
                case SyntaxKind.LoopPromise:
                    return new LoopPromiseSyntax(outer).IsInvariant ? PromiseUse.Checked : PromiseUse.ProofOnly;
                case SyntaxKind.CallExpression when IsLemmaCall(outer):
                    return PromiseUse.ProofOnly;
                case SyntaxKind.AssertStatement or SyntaxKind.Promise:
                    use = PromiseUse.Checked;
                    break;
                default:
                    break;
            }
        }

        return use;
    }

    private bool SharesInPromise(SyntaxNode read, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        SyntaxNode? parent = parents.GetValueOrDefault(read);
        while (parent is { Kind: SyntaxKind.ParenthesizedExpression })
        {
            parent = parents.GetValueOrDefault(parent);
        }

        if (parent is not { Kind: SyntaxKind.Argument })
        {
            return false;
        }

        SyntaxNode? list = parents.GetValueOrDefault(parent);
        SyntaxNode? call = list is null ? null : parents.GetValueOrDefault(list);
        return call is not null && _symbols.GetValueOrDefault(call) is FunctionSymbol { IsBuiltIn: false } && SharesAsArgument(parent, parents);
    }

    private static bool IsEquality(SyntaxNode binary) =>
        new BinarySyntax(binary).Operator.Kind is TokenKind.EqualEqual or TokenKind.BangEqual;

    private bool SharesAsArgument(SyntaxNode argument, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        var syntax = new ArgumentSyntax(argument);
        if (syntax.Marker is { } marker)
        {
            return false;
        }

        SyntaxNode? list = parents.GetValueOrDefault(argument);
        SyntaxNode? call = list is null ? null : parents.GetValueOrDefault(list);
        if (call is not null && (ReferenceEquals(_symbols.GetValueOrDefault(call), CollectionTypes.SetMaker)
            || NamedProperties.IsProperty(_symbols.GetValueOrDefault(call) as FunctionSymbol)))
        {
            return false;
        }

        if (call is null || _symbols.GetValueOrDefault(call) is not FunctionSymbol { IsBuiltIn: false, Foreign: null } function)
        {
            return true;
        }

        SyntaxNode[] arguments = [.. list!.ChildNodes().Where(n => n.Kind == SyntaxKind.Argument)];
        int index = Array.IndexOf(arguments, argument);
        bool anyMut = arguments.Any(a => new ArgumentSyntax(a).Marker is { Kind: TokenKind.MutKeyword });
        return anyMut || index < 0 || index >= function.Parameters.Count
            || function.Parameters[index].Marker != ParameterMarker.None
            || CollectionTypes.HoldsTypeParameter(function.Parameters[index].Type);
    }

    private void NoteCopy(CopyEvent change, CopyEvent? origin)
    {
        SyntaxNode place = change.Place!;
        AgniType type = _types.GetValueOrDefault(place) ?? AgniType.Error;
        string what = type.Kind switch { TypeKind.Map => "map", TypeKind.Set => "set", _ => "list" };
        string name = TextOf(place);
        if (origin is { Kind: CopyEventKind.Alias })
        {
            Note(
                change.Node.Span,
                $"This line copies the {what} '{name}': '{name}' was made on line {LineOf(origin.Node)} from a {what} that is kept elsewhere too, and changing one must not change the other.",
                [Related(origin.Node.Span, $"'{name}' shares a {what} here")]);
        }
        else if (origin is not null)
        {
            Note(
                change.Node.Span,
                $"This line copies the {what} '{name}': it was shared on line {LineOf(origin.Node)}, and a {what} behaves as a value, so changing it here first copies it and leaves the other holder unchanged.",
                [Related(origin.Node.Span, $"'{name}' is shared here")]);
        }
        else if (place.Kind == SyntaxKind.FieldAccessExpression)
        {
            Note(change.Node.Span, $"This line copies the {what} '{name}': a {what} kept inside a record is copied before it is changed, because the record may be shared.", []);
        }
    }

    private int LineOf(SyntaxNode node) => Location(node.Span).Start.Line;

    private void Note(TextSpan span, string message, IReadOnlyList<RelatedLocation> related) =>
        _diagnostics.Add(new Diagnostic(DiagnosticCodes.CollectionCopied.Code, Severity.Note, message, Location(span), related, null));

    private enum PromiseUse
    {
        None,

        Checked,

        ProofOnly,
    }

    private enum CopyEventKind
    {
        Fresh,

        Alias,

        Share,

        Change,
    }

    private sealed record CopyEvent(CopyEventKind Kind, Symbol? Symbol, SyntaxNode Node)
    {
        public SyntaxNode? Place { get; init; }
    }
}
