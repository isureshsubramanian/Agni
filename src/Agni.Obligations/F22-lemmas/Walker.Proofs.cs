using System.Collections.Immutable;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed record ProofEndFrame(CoreProof Proof, Formula Start) : Frame;

internal sealed partial class Walker
{
    private const int MostUnfolds = 64;

    private const int MostUnfoldPaths = 32;

    private readonly Dictionary<Formula, CoreProof> proofStarts = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<Formula, CoreProof> proofEnds = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<string> unfolding = new(StringComparer.Ordinal);

    private int unfolds;

    public List<ProofTrust> Trusts { get; } = [];

    private bool Proving(PathState path) => function.IsLemma || path.Proving.Count > 0;

    private Continuation StartProof(CoreProof proof, PathState path, Continuation next)
    {
        Formula start = Formula.Name(names.Fresh("p_proofstart"));
        proofStarts[start] = proof;
        path.Facts = path.Facts.Add(start);
        path.Proving = path.Proving.Add(proof);
        return new Continuation(new SequenceFrame(proof.Steps, 0), new Continuation(new ProofEndFrame(proof, start), next));
    }

    private Continuation? EndProof(ProofEndFrame done, PathState path, Continuation? rest)
    {
        foreach (CoreProofGoal goal in done.Proof.Goals)
        {
            int known = path.Limits.Count;
            Formula condition = Truth(goal.Condition, null, path, promise: false);
            string? limit = Limits.Sharpen(PathLimit(path, known, Logic.NamesOf(condition)), condition);
            Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, goal.Span, condition, path.Facts, limit) { Proof = done.Proof });
        }

        if (done.Proof.Conclusion is { } conclusion)
        {
            path.Assume(Truth(conclusion, null, path, promise: false));
        }

        Formula end = Formula.Name(names.Fresh("p_proofend"));
        proofEnds[end] = done.Proof;
        path.Facts = path.Facts.Add(end);
        int at = path.Proving.LastIndexOf(done.Proof, ReferenceEqualityComparer.Instance);
        path.Proving = at >= 0 ? path.Proving.RemoveAt(at) : path.Proving;
        return rest;
    }

    private void SettleMarkers()
    {
        if (proofStarts.Count == 0)
        {
            return;
        }

        for (int i = 0; i < Found.Count; i++)
        {
            Found[i] = WithoutMarkers(Found[i]);
        }

        for (int i = 0; i < Cutoffs.Count; i++)
        {
            Cutoffs[i] = WithoutProofFacts(Cutoffs[i]);
        }

        for (int i = 0; i < HintGoals.Count; i++)
        {
            HintGoals[i] = HintGoals[i] with { Obligation = WithoutProofFacts(HintGoals[i].Obligation) };
        }
    }

    private Obligation WithoutProofFacts(Obligation obligation)
    {
        var kept = new List<Formula>(obligation.Assumptions.Count);
        int depth = 0;
        bool any = false;
        foreach (Formula fact in obligation.Assumptions)
        {
            if (proofStarts.ContainsKey(fact))
            {
                depth++;
                any = true;
            }
            else if (proofEnds.ContainsKey(fact))
            {
                depth = Math.Max(0, depth - 1);
                any = true;
            }
            else if (depth == 0)
            {
                kept.Add(fact);
            }
        }

        return any ? obligation with { Assumptions = kept } : obligation;
    }

    private void Trust(CoreFunction callee, PathState path)
    {
        if (callee.IsLemma || CoreWalk.IsPromiseHelper(callee.Name) || CoreDataNames.IsHelper(callee.Name))
        {
            return;
        }

        if (measuring is not null)
        {
            if (!measuring.Contains(callee.Name, StringComparer.Ordinal))
            {
                measuring.Add(callee.Name);
            }

            return;
        }

        var trust = new ProofTrust(function.Name, path.Proving.Count > 0 ? path.Proving[^1] : null, callee.Name);
        if (!Trusts.Any(t => t.Same(trust)))
        {
            Trusts.Add(trust);
        }
    }

    private Obligation WithoutMarkers(Obligation obligation)
    {
        var kept = new List<Formula>(obligation.Assumptions.Count);
        var open = new List<CoreProof>();
        var relies = new List<CoreProof>();
        var within = new Dictionary<CoreProof, List<Formula>>(ReferenceEqualityComparer.Instance);
        bool any = false;
        foreach (Formula fact in obligation.Assumptions)
        {
            if (proofStarts.TryGetValue(fact, out CoreProof? started))
            {
                open.Add(started);
                any = true;
                continue;
            }

            if (proofEnds.TryGetValue(fact, out CoreProof? ended))
            {
                open.Remove(ended);
                if (!relies.Contains(ended))
                {
                    relies.Add(ended);
                }

                any = true;
                continue;
            }

            kept.Add(fact);
            foreach (CoreProof proof in open)
            {
                if (!within.TryGetValue(proof, out List<Formula>? facts))
                {
                    facts = [];
                    within[proof] = facts;
                }

                facts.Add(fact);
            }
        }

        if (!any)
        {
            return obligation;
        }

        return obligation with
        {
            Assumptions = kept,
            Proof = obligation.Proof ?? open.LastOrDefault(),
            ReliesOn = relies,
            StepFacts = [.. relies.Select(r => new StepFacts(r, within.TryGetValue(r, out List<Formula>? facts) ? facts : []))],
        };
    }

    private void Unfold(CoreFunction callee, List<Sym> values, Sym result, bool changes, Formula fits, PathState path)
    {
        if (!Proving(path) || callee.IsLemma || changes || callee.IsAsync || callee.TypeParameters.Count > 0
            || values.Count != callee.Parameters.Count || result is not (IntSym or BoolSym)
            || CoreWalk.IsPromiseHelper(callee.Name) || CoreDataNames.IsHelper(callee.Name)
            || unfolds >= MostUnfolds || Termination.Open(callee, facts) is not null || UsesKeepers(callee) || !unfolding.Add(callee.Name))
        {
            return;
        }

        unfolds++;
        try
        {
            var scope = new Dictionary<int, Sym>();
            for (int i = 0; i < callee.Parameters.Count; i++)
            {
                scope[callee.Parameters[i].Index] = values[i];
            }

            var returned = new List<(Formula Guard, Sym? Value)>();
            int paths = 0;
            if (!UnfoldRun(ImmutableStack.Create<(IReadOnlyList<CoreStatement>, int)>((callee.Body, 0)), scope, fits, path, returned, ref paths))
            {
                return;
            }

            foreach ((Formula guard, Sym? value) in returned)
            {
                if (value is not null && value.GetType() == result.GetType())
                {
                    path.Assume(Formula.IfThen(guard, Same(value, result, path)));
                }
            }
        }
        finally
        {
            unfolding.Remove(callee.Name);
        }
    }

    private bool UnfoldRun(
        ImmutableStack<(IReadOnlyList<CoreStatement> Statements, int Index)> work,
        Dictionary<int, Sym> scope,
        Formula guard,
        PathState path,
        List<(Formula Guard, Sym? Value)> returned,
        ref int paths)
    {
        if (++paths > MostUnfoldPaths)
        {
            return false;
        }

        while (!work.IsEmpty)
        {
            work = work.Pop(out (IReadOnlyList<CoreStatement> Statements, int Index) top);
            if (top.Index >= top.Statements.Count)
            {
                continue;
            }

            CoreStatement statement = top.Statements[top.Index];
            work = work.Push((top.Statements, top.Index + 1));
            switch (statement)
            {
                case CoreSet set:
                    scope[set.Local.Index] = Guarded(guard, path, () => Eval(set.Value, scope, path, promise: false));
                    break;
                case CoreDo effect:
                    Guarded(guard, path, () => Eval(effect.Value, scope, path, promise: false));
                    break;
                case CoreCheck { Kind: CoreCheckKind.Failed }:
                    return true;
                case CoreCheck check:
                {
                    Formula holds = Formula.False;
                    Formula before = guard;
                    Guarded(before, path, () =>
                    {
                        holds = Truth(check.Condition, scope, path, promise: false);
                        return NothingSym.Value;
                    });
                    guard = Formula.Both(guard, holds);
                    break;
                }

                case CoreIf choice:
                {
                    Formula condition = Formula.False;
                    Guarded(guard, path, () =>
                    {
                        condition = Truth(choice.Condition, scope, path, promise: false);
                        return NothingSym.Value;
                    });
                    if (!UnfoldRun(work.Push((choice.Then, 0)), new Dictionary<int, Sym>(scope), Formula.Both(guard, condition), path, returned, ref paths))
                    {
                        return false;
                    }

                    return UnfoldRun(work.Push((choice.Else, 0)), new Dictionary<int, Sym>(scope), Formula.Both(guard, Formula.Negate(condition)), path, returned, ref paths);
                }

                case CoreJump { Kind: CoreJumpKind.Return } jump:
                    returned.Add((guard, jump.Value is null ? null : Guarded(guard, path, () => Eval(jump.Value, scope, path, promise: false))));
                    return true;
                case CoreProof:
                    break;
                default:
                    return false;
            }
        }

        returned.Add((guard, null));
        return true;
    }

    private static Sym Guarded(Formula guard, PathState path, Func<Sym> evaluate)
    {
        ImmutableList<Formula> before = path.Facts;
        path.Facts = before.Add(guard);
        Sym value = evaluate();
        var added = path.Facts.Skip(before.Count + 1).ToList();
        path.Facts = before;
        if (added.Count > 0)
        {
            path.Assume(Formula.IfThen(guard, Formula.AllOf(added)));
        }

        return value;
    }
}
