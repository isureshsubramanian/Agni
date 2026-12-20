using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private List<Sym>? OldValues(CoreFunction callee, List<Sym> entry, PathState path)
    {
        if (callee.Promises.FirstOrDefault(static p => p.Kind == CorePromiseKind.Ensures) is not { } ensures
            || facts.Find(ensures.Helper) is not { } helper)
        {
            return null;
        }

        int olds = helper.Parameters.Count - callee.Parameters.Count - (callee.ReturnType.Kind == CoreTypeKind.Nothing ? 0 : 1);
        if (olds <= 0)
        {
            return [];
        }

        if (entry.Count != callee.Parameters.Count
            || CoreWalk.Statements(callee.Body).OfType<CoreCheck>().FirstOrDefault(c => c.Kind == CoreCheckKind.Ensures
                && c.Condition is CoreCall call && call.Arguments.Count == helper.Parameters.Count) is not { Condition: CoreCall check })
        {
            return null;
        }

        var locals = new List<CoreLocal>();
        foreach (CoreExpression argument in check.Arguments.Skip(check.Arguments.Count - olds))
        {
            if (argument is not CoreRead read)
            {
                return null;
            }

            locals.Add(read.Local);
        }

        int last = -1;
        var set = new HashSet<int>();
        for (int i = 0; i < callee.Body.Count; i++)
        {
            if (callee.Body[i] is CoreSet assigned && locals.Any(l => l.Index == assigned.Local.Index))
            {
                set.Add(assigned.Local.Index);
                last = i;
            }
        }

        if (last < 0 || locals.Any(l => !set.Contains(l.Index)))
        {
            return null;
        }

        var scope = new Dictionary<int, Sym>();
        for (int i = 0; i < callee.Parameters.Count; i++)
        {
            scope[callee.Parameters[i].Index] = entry[i];
        }

        string entered = "old " + callee.Name;
        if (!inlining.Add(entered))
        {
            path.Note(Limits.SelfInlined);
            return null;
        }

        PathState probe = path.Copy();
        int known = probe.Limits.Count;
        PromiseSite? outer = checking;
        List<Formula>? outerGuards = guards;
        checking = null;
        guards = [];
        bool done;
        List<Formula> needed;
        try
        {
            done = Statements(callee, [.. callee.Body.Take(last + 1)], scope, probe, top: false, out _);
        }
        finally
        {
            needed = guards;
            checking = outer;
            guards = outerGuards;
            inlining.Remove(entered);
        }

        if (!done || probe.Limits.Count > known || locals.Any(l => !scope.ContainsKey(l.Index)))
        {
            return null;
        }

        path.Facts = probe.Facts;
        path.Memo = probe.Memo;
        foreach (Formula guard in needed)
        {
            path.Assume(guard);
        }

        return [.. locals.Select(l => scope[l.Index])];
    }
}
