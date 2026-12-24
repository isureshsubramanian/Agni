using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private readonly Stack<OpenVisit> _visits = new();
    private Func<FieldSymbol, TextSpan, CoreExpression?>? _keeperFields;

    private static bool IsKeeperField(FieldSymbol field) => field.Owner.Owner.Definition.IsKeeper;

    private CorePrimitive KeeperGet(CoreExpression keeper, FieldSymbol field, TextSpan span) =>
        new(CoreOperation.KeeperGet, [keeper, FieldNumber(field, span)], Names.TypeOf(field.Type), span);

    private static CoreDo KeeperSet(CoreExpression keeper, FieldSymbol field, CoreExpression value, TextSpan span) =>
        new(new CorePrimitive(CoreOperation.KeeperSet, [keeper, FieldNumber(field, span), value], CoreType.Nothing, span), span);

    private static CoreConstant FieldNumber(FieldSymbol field, TextSpan span) => new(CoreType.IntType, (long)field.Index, span);

    private CoreRead LowerKeeperMake(SyntaxNode call, CaseSymbol made, List<CoreStatement> into)
    {
        var parts = new List<Lowered>();
        foreach (ArgumentSyntax argument in new CallSyntax(call).Arguments)
        {
            parts.Add(LowerPart(argument.Value));
        }

        List<CoreExpression> values = Combine(parts, into);
        var given = new List<CoreExpression>();
        foreach (CoreExpression value in values)
        {
            given.Add(value is CoreConstant ? value : Hold(value, value.Span, into));
        }

        CoreType type = Names.TypeOf(made.Owner.Type);
        CoreLocal keeper = Temporary(type, call.Span);
        into.Add(Set(keeper, new CorePrimitive(CoreOperation.KeeperMake, given, type, call.Span), call.Span));
        AddKeeperInvariantChecks(
            made.Owner.Definition,
            keeper,
            (field, _) => field.Index < given.Count && ReferenceEquals(made.Fields[field.Index], field) ? given[field.Index] : null,
            CoreCheckKind.KeeperMade,
            KeeperWords(made.Owner.Name),
            call.Span,
            into);
        return new CoreRead(keeper, call.Span);
    }

    private CoreRead LowerWithValue(SyntaxNode node, List<CoreStatement> into)
    {
        CoreLocal result = Temporary(Names.TypeOf(_file.TypeOf(node)), node.Span);
        LowerWith(node, into, result);
        return new CoreRead(result, node.Span);
    }

    private void LowerWith(SyntaxNode node, List<CoreStatement> into, CoreLocal? result)
    {
        if (_visits.Count > 0)
        {
            throw Unexpected(node, "opens a visit inside another visit");
        }

        var syntax = new WithSyntax(node);
        SyntaxNode block = syntax.Body ?? throw Unexpected(node, "has no block");
        TextSpan start = node.FirstToken.Span;
        var targets = new List<VisitTarget>();
        foreach (SyntaxNode target in syntax.Targets)
        {
            SyntaxNode name = Unwrap(target);
            DataTypeSymbol keeper = _file.TypeOf(name).Data?.Definition is { IsKeeper: true } found
                ? found
                : throw Unexpected(target, "names no keeper");
            targets.Add(new VisitTarget(LocalOf(name), TextOf(name), keeper));
        }

        var visit = new OpenVisit(targets, new HashSet<int>(_loops));
        into.Add(KeeperDoor(CoreOperation.KeeperEnter, visit, start));
        List<CoreStatement> body;
        _visits.Push(visit);
        try
        {
            body = result is null ? LowerBlock(block) : Finish(LowerValueBlock(block), result, block);
        }
        finally
        {
            _visits.Pop();
        }

        body = ReleaseOnExits(body, visit);
        into.AddRange(body);
        if (!AlwaysLeaves(body))
        {
            into.AddRange(VisitExit(visit, block.LastToken.Span));
        }
    }

    private List<CoreStatement> ReleaseOnExits(IReadOnlyList<CoreStatement> statements, OpenVisit visit)
    {
        var changed = new List<CoreStatement>();
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreJump { Kind: CoreJumpKind.Return, Value: { } value } jump when !IsStable(value):
                    CoreLocal held = Temporary(value.Type, jump.Span);
                    changed.Add(Set(held, value, jump.Span));
                    changed.AddRange(VisitExit(visit, jump.Span));
                    changed.Add(jump with { Value = new CoreRead(held, jump.Span) });
                    break;
                case CoreJump { Kind: CoreJumpKind.Return } jump:
                    changed.AddRange(VisitExit(visit, jump.Span));
                    changed.Add(jump);
                    break;
                case CoreJump { Loop: { } loop } jump when visit.OuterLoops.Contains(loop):
                    changed.AddRange(VisitExit(visit, jump.Span));
                    changed.Add(jump);
                    break;
                case CoreIf choice:
                    changed.Add(choice with { Then = ReleaseOnExits(choice.Then, visit), Else = ReleaseOnExits(choice.Else, visit) });
                    break;
                case CoreSequenceLoop loop:
                    changed.Add(loop with { Before = ReleaseOnExits(loop.Before, visit), Body = ReleaseOnExits(loop.Body, visit) });
                    break;
                case CoreLoop loop:
                    changed.Add(loop with
                    {
                        Before = ReleaseOnExits(loop.Before, visit),
                        Body = ReleaseOnExits(loop.Body, visit),
                        Next = ReleaseOnExits(loop.Next, visit),
                    });
                    break;
                default:
                    changed.Add(statement);
                    break;
            }
        }

        return changed;
    }

    private static bool AlwaysLeaves(IReadOnlyList<CoreStatement> statements) => statements.Count > 0 && statements[^1] switch
    {
        CoreJump => true,
        CoreIf choice => AlwaysLeaves(choice.Then) && AlwaysLeaves(choice.Else),
        _ => false,
    };

    private List<CoreStatement> VisitExit(OpenVisit visit, TextSpan at)
    {
        var statements = new List<CoreStatement>();
        foreach (VisitTarget target in visit.Targets)
        {
            CoreLocal local = target.Local;
            AddKeeperInvariantChecks(
                target.Keeper,
                local,
                (field, span) => KeeperGet(new CoreRead(local, span), field, span),
                CoreCheckKind.KeeperVisitEnd,
                target.Name,
                at,
                statements);
        }

        statements.Add(KeeperDoor(CoreOperation.KeeperLeave, visit, at));
        return statements;
    }

    private static CoreDo KeeperDoor(CoreOperation operation, OpenVisit visit, TextSpan at) =>
        new(new CorePrimitive(operation, [.. visit.Targets.Select(t => new CoreRead(t.Local, at))], CoreType.Nothing, at), at);

    private void AddKeeperInvariantChecks(
        DataTypeSymbol keeper,
        CoreLocal receiver,
        Func<FieldSymbol, TextSpan, CoreExpression?> fields,
        CoreCheckKind kind,
        string promiser,
        TextSpan at,
        List<CoreStatement> into)
    {
        if (keeper.Declaration is not { Kind: SyntaxKind.KeeperDeclaration } declaration)
        {
            return;
        }

        CheckedFile declaringFile = Names.FileOf(keeper) ?? _file;
        CheckedFile caller = _file;
        Func<FieldSymbol, TextSpan, CoreExpression?>? outerFields = _keeperFields;
        CoreLocal? outerReceiver = _receiver;
        bool atUse = kind == CoreCheckKind.KeeperVisitEnd || !ReferenceEquals(declaringFile, caller);
        var checks = atUse ? new List<CoreStatement>() : into;
        try
        {
            _file = declaringFile;
            _keeperFields = fields;
            _receiver = receiver;
            foreach (SyntaxNode invariant in new KeeperSyntax(declaration).Invariants)
            {
                SyntaxNode condition = Expression(invariant);
                string description = "invariant " + Formatter.OneLine(declaringFile.Tree, condition);
                CoreExpression kept = LowerValue(condition, checks);
                checks.Add(new CoreCheck(kind, kept, description, at) { Promiser = promiser });
            }
        }
        finally
        {
            _file = caller;
            _keeperFields = outerFields;
            _receiver = outerReceiver;
        }

        if (atUse)
        {
            into.AddRange(new ModulePositions(0, at).Statements(checks));
        }
    }

    internal static string KeeperInvariantName(string keeper, int number) =>
        keeper + "$keeper$invariant$" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public CoreFunction LowerKeeperInvariant(DataTypeSymbol keeper, SyntaxNode invariant, string name)
    {
        var receiver = new CoreLocal(_locals.Count, "$self", Names.TypeOf(keeper.Type), CoreLocalKind.Parameter, keeper.NameSpan);
        _locals.Add(receiver);
        _receiver = receiver;
        SyntaxNode condition = Expression(invariant);
        var body = new List<CoreStatement>();
        CoreExpression kept = LowerValue(condition, body);
        body.Add(new CoreJump(CoreJumpKind.Return, null, kept, condition.Span));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, [receiver], CoreType.Bool, [.. _locals], body, invariant.Span, invariant.Span)
        {
            IsPromise = true,
        };
    }

    private static string KeeperWords(string typeName)
    {
        var words = new StringBuilder();
        for (int i = 0; i < typeName.Length; i++)
        {
            char letter = typeName[i];
            if (i > 0 && char.IsUpper(letter) && !char.IsUpper(typeName[i - 1]))
            {
                words.Append(' ');
            }

            words.Append(char.ToLowerInvariant(letter));
        }

        return words.ToString();
    }

    private sealed record VisitTarget(CoreLocal Local, string Name, DataTypeSymbol Keeper);

    private sealed record OpenVisit(IReadOnlyList<VisitTarget> Targets, IReadOnlySet<int> OuterLoops);
}
