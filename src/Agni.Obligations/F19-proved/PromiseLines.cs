using Agni.Core;

namespace Agni.Obligations;

internal static class PromiseLines
{
    internal static List<ObligationResult> Run(
        CoreProgram program,
        ObligationSet set,
        List<ObligationResult> results,
        Func<IReadOnlyList<Obligation>, List<ObligationResult>> prove, CancellationToken cancellationToken)
    {
        if (!results.Any(static r => r.Obligation.Leans.Count > 0))
        {
            return results;
        }

        List<ObligationResult> settled = ProofSteps.Settle(program, set, results, o => prove([o])[0], cancellationToken).Results;
        var holds = new Dictionary<(string Function, int Group, string Helper), bool>();
        var final = new List<ObligationResult>(results);
        foreach (int i in Enumerable.Range(0, results.Count).OrderBy(i => results[i].Obligation.Leans.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Obligation obligation = results[i].Obligation;
            bool proved = settled[i].Proved;
            if (proved && obligation.Alone is { } alone
                && obligation.Leans.FirstOrDefault(l => !holds.TryGetValue((obligation.Function, obligation.Group, l.Helper), out bool held) || !held) is { } weak)
            {
                Obligation own = obligation with { Assumptions = alone, Alone = null };
                ObligationResult retried = prove([own])[0];
                final[i] = retried.Proved ? retried : Lean(retried, weak);
                proved = retried.Proved;
            }

            if (obligation.Kind is ObligationKind.Ensures or ObligationKind.Requires && obligation.Helper is { } helper && obligation.Group > 0)
            {
                (string, int, string) key = (obligation.Function, obligation.Group, helper);
                holds[key] = (!holds.TryGetValue(key, out bool before) || before) && proved;
            }
        }

        return final;
    }

    private static ObligationResult Lean(ObligationResult result, PromiseLean weak) =>
        result with
        {
            Proved = false,
            Reason = "it relies on '" + weak.Text + "', which is not proved",
            Certificate = null,
            CandidateProblem = null,
            Counterexample = null,
            ReliesOnUnproved = true,
        };
}
