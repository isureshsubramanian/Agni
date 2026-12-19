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

        foreach (CopyEvent change in events.Where(e => e.Kind == CopyEventKind.Change))
        {
            NoteCopy(change, events, parents);
        }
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

    private void NoteCopy(CopyEvent change, List<CopyEvent> events, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        SyntaxNode place = change.Place!;
        AgniType type = _types.GetValueOrDefault(place) ?? AgniType.Error;
        string what = type.Kind == TypeKind.Map ? "map" : "list";
        string name = TextOf(place);
        if (change.Symbol is null)
        {
            if (place.Kind == SyntaxKind.FieldAccessExpression)
            {
                Note(change.Node.Span, $"This line copies the {what} '{name}': a {what} kept inside a record is copied before it is changed, because the record may be shared.", []);
            }

            return;
        }

        int at = change.Node.Span.Start;
        CopyEvent? start = events.LastOrDefault(e => e.Kind is CopyEventKind.Fresh or CopyEventKind.Alias
            && ReferenceEquals(e.Symbol, change.Symbol) && e.Node.Span.Start < at);
        if (start is { Kind: CopyEventKind.Alias })
        {
            Note(
                change.Node.Span,
                $"This line copies the {what} '{name}': '{name}' was made on line {LineOf(start.Node)} from a {what} that is kept elsewhere too, and changing one must not change the other.",
                [Related(start.Node.Span, $"'{name}' shares a {what} here")]);
            return;
        }

        int from = start?.Node.Span.Start ?? 0;
        CopyEvent? shared = events.LastOrDefault(e => e.Kind == CopyEventKind.Share && ReferenceEquals(e.Symbol, change.Symbol)
            && e.Node.Span.Start > from && e.Node.Span.Start < at);
        if (shared is null && InnermostLoop(change.Node, parents) is { } loop && (start is null || start.Node.Span.Start < loop.Span.Start))
        {
            shared = events.FirstOrDefault(e => e.Kind == CopyEventKind.Share && ReferenceEquals(e.Symbol, change.Symbol)
                && e.Node.Span.Start >= loop.Span.Start && e.Node.Span.End <= loop.Span.End);
        }

        if (shared is null)
        {
            return;
        }

        Note(
            change.Node.Span,
            $"This line copies the {what} '{name}': it was shared on line {LineOf(shared.Node)}, and a {what} behaves as a value, so changing it here first copies it and leaves the other holder unchanged.",
            [Related(shared.Node.Span, $"'{name}' is shared here")]);
    }

    private static SyntaxNode? InnermostLoop(SyntaxNode node, Dictionary<SyntaxNode, SyntaxNode> parents)
    {
        for (SyntaxNode? current = parents.GetValueOrDefault(node); current is not null; current = parents.GetValueOrDefault(current))
        {
            if (current.Kind is SyntaxKind.ForStatement or SyntaxKind.WhileStatement)
            {
                return current;
            }
        }

        return null;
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
