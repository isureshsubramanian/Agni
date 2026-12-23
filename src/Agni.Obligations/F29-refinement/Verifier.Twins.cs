using Agni.Core;

namespace Agni.Obligations;

public static partial class Verifier
{
    private static PromiseVerdict TwinVerdict(CoreProgram program, ProgramFacts facts, CoreFunction function, CoreFunction simple,
        Dictionary<string, FunctionSummary> summaries, List<ObligationResult> results, List<LoopVerdict> loops)
    {
        CorePromise promise = TwinPromises.Describe(function, simple);
        PromiseVerdict verdict = Ensures(program, function, promise, summaries[function.Name], results, ObligationKind.Twin) with { IsTwin = true };
        string atName = "at the return on " + Where(program, function.NameSpan) + ": ";
        if (verdict.Reason.StartsWith(atName, StringComparison.Ordinal))
        {
            verdict = verdict with { Reason = "comparing the two results: " + verdict.Reason[atName.Length..] };
        }
        if (results.FirstOrDefault(r => r.Obligation.Kind == ObligationKind.Twin && r.Obligation.Function == function.Name
            && r.Counterexample is not null) is { Counterexample: { } broken })
        {
            return verdict with { Proved = false, Counterexample = broken, SearchInputCount = null, Reason = broken.Inputs.Count == 0 ? "when run without inputs" : "when run with " + broken.Shown };
        }

        if (results.Any(r => r.Obligation.Function == function.Name && r.Obligation.TwinListBound is not null))
        {
            return verdict with { Proved = false, Reason = "the check follows only bounded lists and loops", SearchInputCount = null };
        }

        if (!verdict.Proved)
        {
            bool lemmaProved = TwinPromises.LemmasOf(program, function, simple).Any(pair =>
                summaries.TryGetValue(pair.Lemma.Name, out FunctionSummary? summary)
                && results.Exists(r => r.Obligation.Kind == ObligationKind.TwinLemma && r.Obligation.Function == function.Name
                    && r.Obligation.Helper == pair.Ensures.Helper && r.Proved)
                && Ensures(program, pair.Lemma, pair.Ensures, summary, results).Proved);
            if (!lemmaProved)
            {
                return verdict;
            }

            verdict = verdict with { Proved = true, Reason = ProvedReason, SearchInputCount = null };
        }

        foreach (CoreFunction current in TwinSafetyFunctions(program, facts, function, simple))
        {
            string? reason = !Finishes(program, facts, summaries, current, results) ? "always finishes"
                : results.Exists(r => r.Obligation.Function == current.Name && IsTwinSafety(r.Obligation) && !r.Proved) ? "runs without stopping" : null;
            if (reason is not null)
            {
                return verdict with { Proved = false, Reason = "it is not proved that " + current.Name + " " + reason, SearchInputCount = null };
            }
        }

        return LoopVerdicts.Relying(program, verdict, true, results, loops);
    }

    internal static bool IsTwinSafety(Obligation obligation) =>
        obligation.Kind is not (ObligationKind.Twin or ObligationKind.TwinLemma or ObligationKind.ProofStep)
        && obligation.Proof is null;

    internal static IEnumerable<CoreFunction> TwinSafetyFunctions(
        CoreProgram program, ProgramFacts facts, CoreFunction function, CoreFunction simple)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<CoreFunction>([function, simple]);
        while (pending.TryDequeue(out CoreFunction? current))
        {
            if (!visited.Add(current.Name))
            {
                continue;
            }

            yield return current;
            foreach (CoreFunction callee in program.Functions.Where(f => !f.IsLemma && !CoreWalk.IsPromiseHelper(f.Name)
                && !CoreDataNames.IsHelper(f.Name) && facts.Calls(current.Name, f.Name)))
            {
                pending.Enqueue(callee);
            }
        }
    }
}
