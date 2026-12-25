using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private readonly Dictionary<int, Term> rowCounts = [];

    private OpaqueSym DatabaseCall(CoreDatabaseCall call, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        if (call.Database is { } database)
        {
            Eval(database, scope, path, promise);
        }

        if (call.Values is { } values)
        {
            Eval(values, scope, path, promise);
        }

        Sym? most = call.Most is { } limit ? Eval(limit, scope, path, promise) : null;
        ForgetAllKeepers(path);
        path.Note(Limits.Database);
        var answer = new OpaqueSym(++opaque, call.Type);
        if (call.Action is CoreDatabaseAction.Read or CoreDatabaseAction.ChangeRead && !promise && binders.Count == 0)
        {
            Term count = Term.Name(names.Fresh("rows"));
            names.Limited.TryAdd(count.Text, Limits.Database);
            path.Assume(Ranges.Within(count, BigInteger.Zero, LargestCount));
            if (most is IntSym { Term: var atMost })
            {
                path.Assume(Formula.IfThen(Formula.AtMost(Zero, atMost), Formula.AtMost(count, atMost)));
            }

            rowCounts[answer.Id] = count;
        }

        return answer;
    }

    private Sym DatabaseValue(CoreDatabaseValue value, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var arguments = value.Arguments.Select(a => Eval(a, scope, path, promise)).ToList();
        return value.Part == CoreDatabasePart.Count && arguments is [OpaqueSym answer] && rowCounts.TryGetValue(answer.Id, out Term? count)
            ? new IntSym(count)
            : Limited(Limits.Database, value.Type, "stored", path);
    }

    private List<(CoreLocal Local, Term Length)> DatabaseListsAtEntry(CoreLoop loop, PathState path)
    {
        if (!DatabaseUse.ReadsRows(loop))
        {
            return [];
        }

        IReadOnlyList<CoreStatement> all = [.. loop.Before, .. loop.Body, .. loop.Next];
        var statements = CoreWalk.Statements(all).ToList();
        var nested = statements.Where(static s => s is CoreLoop or CoreSequenceLoop).SelectMany(static s => CoreWalk.Statements([s]))
            .ToHashSet<CoreStatement>(ReferenceEqualityComparer.Instance);
        var referenced = CoreWalk.Expressions(all).Concat(CoreWalk.Within(loop.Condition)).OfType<CoreRef>().Select(static r => r.Local.Index).ToHashSet();
        var found = new List<(CoreLocal Local, Term Length)>();
        foreach (IGrouping<int, CoreSet> sets in statements.OfType<CoreSet>().GroupBy(static s => s.Local.Index))
        {
            if (sets.ToList() is [{ Value: CorePrimitive { Operation: CoreOperation.ListPush, Arguments: [CoreRead from, _] } } push]
                && from.Local.Index == sets.Key && !nested.Contains(push) && !referenced.Contains(sets.Key)
                && Read(push.Local, null, path) is ListSym before)
            {
                found.Add((push.Local, before.Length));
            }
        }

        return found;
    }

    private void DatabaseListsInLoop(List<(CoreLocal Local, Term Length)> gathered, Term start, Term now, PathState path)
    {
        foreach ((CoreLocal local, Term before) in gathered)
        {
            if (Read(local, null, path) is ListSym list)
            {
                path.Assume(Formula.AtMost(Term.Add(list.Length, start), Term.Add(before, now)));
                if (list.List.Kind == TermKind.Name)
                {
                    names.Limited.TryAdd(list.List.Text, Limits.Database);
                }
            }
        }
    }
}
