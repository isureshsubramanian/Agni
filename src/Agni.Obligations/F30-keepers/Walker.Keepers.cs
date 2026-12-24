using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private readonly Dictionary<int, KeeperSym> keeperHandles = [];

    private readonly Dictionary<string, HashSet<string>> keeperWrites = new(StringComparer.Ordinal);

    private HashSet<CorePrimitive>? firstVisits;

    private List<string>? promisedInCheck;

    private bool ignoresPromises;

    private static bool IsKeeperOperation(CoreOperation operation) => operation is CoreOperation.KeeperMake or CoreOperation.KeeperGet
        or CoreOperation.KeeperSet or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave;

    private KeeperSym NewKeeper(CoreDataType data, CoreType type)
    {
        var made = new KeeperSym(++opaque, data, type);
        keeperHandles[made.Id] = made;
        return made;
    }

    private void PrepareKeeperInputs(List<Sym> arguments, PathState path)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] is not KeeperSym keeper)
            {
                continue;
            }

            string name = function.Parameters[i].Name.TrimStart('$');
            var entry = new List<Sym>();
            for (int f = 0; f < keeper.Fields.Count; f++)
            {
                Sym value = Fresh(keeper.Fields[f].Type, name + "_" + keeper.Fields[f].Name, path, 1);
                entry.Add(value);
                path.KeeperFields = path.KeeperFields.SetItem((keeper.Id, f), value);
            }

            keeper.Entry = entry;
        }
    }

    private Sym Keeper(CorePrimitive primitive, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var values = new List<Sym>();
        foreach (CoreExpression argument in primitive.Arguments)
        {
            values.Add(Eval(argument, scope, path, promise));
        }

        switch (primitive.Operation)
        {
            case CoreOperation.KeeperMake:
                return program.FindDataType(primitive.Type.Name) is { IsKeeper: true } data
                    ? NewKeeper(data, primitive.Type)
                    : Limited(Limits.Unknown, primitive.Type, "keeper", path);
            case CoreOperation.KeeperGet:
                return KeeperRead(primitive, values, path);
            case CoreOperation.KeeperSet:
                KeeperWrite(primitive, values, path);
                return NothingSym.Value;
            case CoreOperation.KeeperEnter:
                EnterVisit(primitive, values, path);
                return NothingSym.Value;
            default:
                path.KeeperFields = path.KeeperFields.Clear();
                return NothingSym.Value;
        }
    }

    private static int? FieldNumber(CorePrimitive primitive) =>
        primitive.Arguments.Count > 1 && primitive.Arguments[1] is CoreConstant { Value: long field } && field >= 0 && field < int.MaxValue
            ? (int)field
            : null;

    private Sym KeeperRead(CorePrimitive primitive, List<Sym> values, PathState path)
    {
        if (values[0] is not KeeperSym keeper || FieldNumber(primitive) is not { } field || field >= keeper.Fields.Count)
        {
            return Limited(Limits.Unknown, primitive.Type, "field", path);
        }

        if (path.KeeperFields.TryGetValue((keeper.Id, field), out Sym? known))
        {
            return known;
        }

        Sym fresh = Fresh(keeper.Fields[field].Type, keeper.Fields[field].Name, path, 1);
        path.KeeperFields = path.KeeperFields.SetItem((keeper.Id, field), fresh);
        return fresh;
    }

    private void KeeperWrite(CorePrimitive primitive, List<Sym> values, PathState path)
    {
        if (values[0] is not KeeperSym keeper || FieldNumber(primitive) is not { } field || field >= keeper.Fields.Count)
        {
            path.Note(Limits.Unknown);
            ForgetKeepers(null, path);
            return;
        }

        foreach ((int Keeper, int Field) key in path.KeeperFields.Keys.ToList())
        {
            if (key.Keeper != keeper.Id && key.Field == field && keeperHandles.TryGetValue(key.Keeper, out KeeperSym? other)
                && string.Equals(other.Data.Name, keeper.Data.Name, StringComparison.Ordinal))
            {
                path.KeeperFields = path.KeeperFields.SetItem(key, Fresh(other.Fields[field].Type, other.Fields[field].Name, path, 1));
            }
        }

        path.KeeperFields = path.KeeperFields.SetItem((keeper.Id, field), values[2]);
    }

    private void EnterVisit(CorePrimitive primitive, List<Sym> values, PathState path)
    {
        firstVisits ??= FirstVisits(function.Body);
        bool first = firstVisits.Contains(primitive);
        path.KeeperFields = path.KeeperFields.Clear();
        var entered = new List<KeeperSym>();
        foreach (Sym value in values)
        {
            if (value is not KeeperSym keeper)
            {
                path.Note(Limits.Unknown);
                continue;
            }

            if (entered.Exists(k => k.Id == keeper.Id))
            {
                continue;
            }

            entered.Add(keeper);
            bool fromInput = first && keeper.Entry is { } entry && entry.Count == keeper.Fields.Count && !path.KeepersVisited.Contains(keeper.Id);
            for (int f = 0; f < keeper.Fields.Count; f++)
            {
                Sym now = fromInput ? keeper.Entry![f] : Fresh(keeper.Fields[f].Type, keeper.Fields[f].Name, path, 1);
                path.KeeperFields = path.KeeperFields.SetItem((keeper.Id, f), now);
            }

            path.KeepersVisited = path.KeepersVisited.Add(keeper.Id);
        }

        PromiseSite? outer = checking;
        checking = null;
        try
        {
            foreach (KeeperSym keeper in entered)
            {
                if (keeper.Data.KeeperInvariants.Count == 0 && !keeper.Data.KeeperRulesKnown)
                {
                    path.Note(Limits.KeeperElsewhere);
                }

                foreach (string helper in keeper.Data.KeeperInvariants)
                {
                    path.Assume(Inline(helper, [keeper], path));
                }
            }
        }
        finally
        {
            checking = outer;
        }
    }

    private static HashSet<CorePrimitive> FirstVisits(IReadOnlyList<CoreStatement> body)
    {
        var found = new HashSet<CorePrimitive>(ReferenceEqualityComparer.Instance);
        Collect(body);
        return found;

        void Collect(IReadOnlyList<CoreStatement> statements)
        {
            foreach (CoreStatement statement in statements)
            {
                switch (statement)
                {
                    case CoreDo { Value: CorePrimitive { Operation: CoreOperation.KeeperEnter } enter }:
                        found.Add(enter);
                        break;
                    case CoreIf choice:
                        Collect(choice.Then);
                        Collect(choice.Else);
                        break;
                    default:
                        break;
                }
            }
        }
    }

    private void ForgetKeepers(HashSet<string>? types, PathState path)
    {
        foreach ((int Keeper, int Field) key in path.KeeperFields.Keys.ToList())
        {
            if (!keeperHandles.TryGetValue(key.Keeper, out KeeperSym? keeper))
            {
                path.KeeperFields = path.KeeperFields.Remove(key);
                continue;
            }

            if (types is null || types.Contains(keeper.Data.Name))
            {
                path.KeeperFields = path.KeeperFields.SetItem(key, Fresh(keeper.Fields[key.Field].Type, keeper.Fields[key.Field].Name, path, 1));
            }
        }
    }

    private void ForgetAllKeepers(PathState path)
    {
        if (!path.KeeperFields.IsEmpty)
        {
            ForgetKeepers(null, path);
        }
    }

    private void KeepersAfterCall(CoreFunction callee, PathState path)
    {
        HashSet<string> written = KeeperWrites(callee.Name);
        if (written.Count > 0)
        {
            ForgetKeepers(written, path);
        }
    }

    private HashSet<string> KeeperWrites(string name)
    {
        if (keeperWrites.TryGetValue(name, out HashSet<string>? known))
        {
            return known;
        }

        var written = new HashSet<string>(StringComparer.Ordinal);
        keeperWrites[name] = written;
        var pending = new Stack<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { name };
        pending.Push(name);
        while (pending.TryPop(out string? next))
        {
            if (program.FindFunction(next) is not { } callee)
            {
                continue;
            }

            foreach (CoreExpression expression in CoreWalk.Expressions(callee.Body))
            {
                switch (expression)
                {
                    case CorePrimitive { Operation: CoreOperation.KeeperSet, Arguments: [CoreExpression target, ..] }:
                        written.Add(target.Type.Name);
                        break;
                    case CoreCall call when seen.Add(call.Function):
                        pending.Push(call.Function);
                        break;
                    default:
                        break;
                }
            }
        }

        return written;
    }

    private bool UsesKeepers(CoreFunction callee)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { callee.Name };
        var pending = new Stack<CoreFunction>();
        pending.Push(callee);
        while (pending.TryPop(out CoreFunction? next))
        {
            foreach (CoreExpression expression in CoreWalk.Expressions(next.Body))
            {
                if (expression is CorePrimitive { Operation: var operation } && IsKeeperOperation(operation))
                {
                    return true;
                }

                if (expression is CoreCall call && seen.Add(call.Function) && program.FindFunction(call.Function) is { } inner)
                {
                    pending.Push(inner);
                }
            }
        }

        return false;
    }

    private void KeepersInLoop(CoreLoop loop, PathState path)
    {
        if (path.KeeperFields.IsEmpty)
        {
            return;
        }

        IReadOnlyList<CoreStatement> all = [.. loop.Before, .. loop.Body, .. loop.Next];
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreExpression expression in CoreWalk.Expressions(all).Concat(CoreWalk.Within(loop.Condition)))
        {
            switch (expression)
            {
                case CorePrimitive { Operation: CoreOperation.KeeperSet, Arguments: [CoreExpression target, ..] }:
                    written.Add(target.Type.Name);
                    break;
                case CoreCall call:
                    written.UnionWith(KeeperWrites(call.Function));
                    break;
                default:
                    break;
            }
        }

        if (written.Count > 0)
        {
            ForgetKeepers(written, path);
            path.Note(Limits.KeeperLoop);
        }
    }

    private void KeeperCheck(CoreCheck check, PathState path)
    {
        int known = path.Limits.Count;
        PathState before = path.Copy();
        promisedInCheck = [];
        Formula condition = Truth(check.Condition, null, path, promise: false);
        IReadOnlyList<string> promised = [.. promisedInCheck];
        (Formula, IReadOnlyList<Formula>)? unpromised = null;
        if (promised.Count > 0 && path.Lines.Count == 0 && !CoreWalk.Statements(function.Body).OfType<CoreProof>().Any())
        {
            int found = Found.Count;
            ignoresPromises = true;
            unpromised = (Truth(check.Condition, null, before, promise: false), before.Facts);
            ignoresPromises = false;
            Found.RemoveRange(found, Found.Count - found);
        }

        promisedInCheck = null;
        if (!Proving(path))
        {
            string? limit = Limits.Sharpen(PathLimit(path, known, Logic.NamesOf(condition)), condition);
            Found.Add(new Obligation(function.Name, ObligationKind.KeeperInvariant, null, null, check.Span, condition, path.Facts, limit) { Check = check, Promised = promised, Unpromised = unpromised });
        }

        path.Assume(condition);
    }
}
