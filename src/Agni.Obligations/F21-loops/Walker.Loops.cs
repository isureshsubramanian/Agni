using System.Numerics;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private Continuation EnterLoop(CoreLoop loop, PathState path, Continuation next)
    {
        CoreLoopPromise[] invariants = [.. loop.Promises.Where(p => p.IsInvariant && !Mode.Dropped.Contains(p.Helper))];
        foreach (CoreLoopPromise invariant in invariants)
        {
            Prove(ObligationKind.InvariantStart, invariant.Helper, invariant.Span, path, probe => Holds(invariant, probe));
        }

        Term? start = null;
        Term? end = null;
        if (loop.Counter is { } counter)
        {
            start = AsTerm(Read(counter.Counter, null, path), path);
            end = AsTerm(Read(counter.End, null, path), path);
        }

        List<(CoreLocal Local, Term Length)> gathered = DatabaseListsAtEntry(loop, path);
        CheckHintsAtEntry(loop, path);
        Havoc(loop, path);
        int loopFrom = path.Facts.Count;
        AssumeHints(loop, path);
        if (loop.Counter is { } counted && start is not null && end is not null)
        {
            Term now = AsTerm(Read(counted.Counter, null, path), path);
            path.Assume(Formula.AtMost(start, now));
            path.Assume(Formula.Either(Formula.Equal(now, start), Formula.AtMost(now, end)));
            if (loop.Parallel is { } parallel && Read(parallel.Output, null, path) is ListSym prefix)
            {
                path.Assume(Formula.Equal(prefix.Length, now));
            }

            DatabaseListsInLoop(gathered, start, now, path);
        }

        LoopFacts(path, loopFrom);

        foreach (CoreLoopPromise invariant in invariants)
        {
            path.Assume(Holds(invariant, path));
        }

        MeasureValue? measure = loop.Promises.FirstOrDefault(static p => !p.IsInvariant) is { } shrinking ? Measured(probe => Measure(shrinking, probe), path) : null;
        return new Continuation(new SequenceFrame(loop.Before, 0), new Continuation(new LoopTestFrame(loop, measure), next));
    }

    private void BackEdge(BackEdgeFrame back, PathState path)
    {
        CheckHintsKept(back.Loop, path);
        foreach (CoreLoopPromise invariant in back.Loop.Promises.Where(p => p.IsInvariant && !Mode.Dropped.Contains(p.Helper)))
        {
            Prove(ObligationKind.InvariantKept, invariant.Helper, invariant.Span, path, probe => Holds(invariant, probe));
        }

        if (back.Loop.Promises.FirstOrDefault(static p => !p.IsInvariant) is { } shrinking && back.Measure is { } before)
        {
            Prove(ObligationKind.DecreasesBounded, shrinking.Helper, shrinking.Span, path, _ => Formula.AtMost(Term.Number(BigInteger.Zero), before.Value), before);
            Prove(ObligationKind.DecreasesShrinks, shrinking.Helper, shrinking.Span, path, probe => Formula.Below(Measure(shrinking, probe), before.Value), before);
        }
    }

    private void CallsItself(CoreLoopPromise shrinking, CoreCall call, List<Sym> values, PathState path)
    {
        if (entryMeasure is not { } before)
        {
            return;
        }

        Prove(ObligationKind.DecreasesBounded, shrinking.Helper, call.Span, path, _ => Formula.AtMost(Term.Number(BigInteger.Zero), before.Value), before);
        Prove(ObligationKind.DecreasesShrinks, shrinking.Helper, call.Span, path, probe => Formula.Below(InlineTerm(shrinking.Helper, values, probe), before.Value), before);
    }

    private void CallsInCircle(CoreLoopPromise mine, CoreLoopPromise theirs, CoreCall call, List<Sym> values, PathState path)
    {
        if (entryMeasure is not { } before)
        {
            return;
        }

        Prove(ObligationKind.DecreasesBounded, mine.Helper, call.Span, path, _ => Formula.AtMost(Term.Number(BigInteger.Zero), before.Value), before);
        Prove(ObligationKind.DecreasesShrinks, mine.Helper, call.Span, path, probe => Formula.Below(InlineTerm(theirs.Helper, values, probe), before.Value), before);
    }

    private Formula Holds(CoreLoopPromise promise, PathState path) =>
        Inline(promise.Helper, [.. promise.Arguments.Select(a => Eval(a, null, path, promise: false))], path);

    private Term Measure(CoreLoopPromise promise, PathState path) =>
        InlineTerm(promise.Helper, [.. promise.Arguments.Select(a => Eval(a, null, path, promise: false))], path);

    private void Prove(ObligationKind kind, string helper, TextSpan span, PathState path, Func<PathState, Formula> goal, MeasureValue? measure = null)
    {
        PathState probe = path.Copy();
        if (measure is not null)
        {
            Recall(measure, probe);
        }

        int known = probe.Limits.Count;
        PromiseSite? outer = checking;
        List<string>? outerMeasuring = measuring;
        List<string>? trusting = measure is null ? null : [.. measure.Trusting];
        measuring = trusting;
        checking = kind is ObligationKind.InvariantStart or ObligationKind.InvariantKept ? new PromiseSite(kind, helper, span, null) : null;
        Formula condition;
        try
        {
            condition = goal(probe);
        }
        finally
        {
            checking = outer;
            measuring = outerMeasuring;
        }

        string? limit = Limits.Sharpen(PathLimit(probe, known, Logic.NamesOf(condition)), condition);
        Found.Add(new Obligation(function.Name, kind, helper, null, span, condition, probe.Facts, limit) { Trusting = trusting ?? [] });
    }
}
