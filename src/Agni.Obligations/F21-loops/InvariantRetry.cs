using Agni.Core;

namespace Agni.Obligations;

internal static class InvariantRetry
{
    internal sealed record Outcome(ObligationSet Set, List<ObligationResult> Results, HashSet<string> Retried);

    private readonly record struct Key(string Function, ObligationKind Kind, string? Helper, int Start, int Length);

    internal static Outcome Run(
        CoreProgram program,
        ObligationSet set,
        List<ObligationResult> first,
        Func<IReadOnlyList<Obligation>, List<ObligationResult>> prove,
        ProofEffort effort,
        CancellationToken cancellationToken)
    {
        var crowded = LoopVerdicts.Crowded(set).Keys.ToHashSet(StringComparer.Ordinal);
        List<ObligationResult> settled = ProofSteps.Settle(program, set, first, o => prove([o])[0], cancellationToken).Results;
        List<LoopVerdict> weak = [.. LoopVerdicts.Judge(program, set, settled, cancellationToken)
            .Where(l => l.Promise.IsInvariant && !l.Proved && !crowded.Contains(l.Function)
                && !string.Equals(l.Reason, LoopVerdicts.NotReached, StringComparison.Ordinal))];
        var empty = new HashSet<string>(StringComparer.Ordinal);
        if (weak.Count == 0)
        {
            return new Outcome(set, first, empty);
        }

        var unproved = weak.Select(static l => l.Promise.Helper).ToHashSet(StringComparer.Ordinal);
        var only = weak.Select(static l => l.Function).ToHashSet(StringComparer.Ordinal);
        var dropped = new HashSet<string>(unproved, StringComparer.Ordinal);
        var invariants = LoopVerdicts.All(program, cancellationToken)
            .Where(p => p.Promise.IsInvariant && only.Contains(p.Function))
            .ToList();
        var unusable = new HashSet<string>(StringComparer.Ordinal);
        List<ObligationResult> again = [];
        bool stable = false;
        for (int round = 0; round <= invariants.Count && !stable; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObligationSet retried = RangeHints.Without(program, effort, dropped, only, cancellationToken);
            unusable = LoopVerdicts.Crowded(retried).Keys.ToHashSet(StringComparer.Ordinal);
            again = prove(retried.Obligations);
            List<ObligationResult> probe = Merge(program, first, settled, again, weak, unproved, dropped, only, unusable);
            var probeSet = new ObligationSet([.. probe.Select(static r => r.Obligation)], set.Functions) { Tests = set.Tests, Trusts = set.Trusts };
            List<ObligationResult> probeSettled = ProofSteps.Settle(program, probeSet, probe, o => prove([o])[0], cancellationToken).Results;
            var newly = LoopVerdicts.Judge(program, probeSet, probeSettled, cancellationToken)
                .Where(l => l.Promise.IsInvariant && !l.Proved && only.Contains(l.Function) && !unusable.Contains(l.Function) && !dropped.Contains(l.Promise.Helper))
                .Select(static l => l.Promise.Helper)
                .ToList();
            stable = newly.Count == 0;
            dropped.UnionWith(newly);
        }

        if (!stable)
        {
            unusable.UnionWith(only);
        }

        List<ObligationResult> results = Merge(program, first, settled, again, weak, unproved, dropped, only, unusable);
        return new Outcome(new ObligationSet([.. results.Select(static r => r.Obligation)], set.Functions) { Tests = set.Tests, Trusts = set.Trusts }, results, only);
    }

    private static List<ObligationResult> Merge(
        CoreProgram program,
        List<ObligationResult> first,
        List<ObligationResult> settled,
        List<ObligationResult> again,
        List<LoopVerdict> weak,
        HashSet<string> unproved,
        HashSet<string> dropped,
        HashSet<string> only,
        HashSet<string> unusable)
    {
        var results = new List<ObligationResult>(first.Count + again.Count);
        for (int i = 0; i < first.Count; i++)
        {
            if (!only.Contains(first[i].Obligation.Function))
            {
                results.Add(first[i]);
            }
        }

        foreach (string function in only)
        {
            LoopVerdict cause = weak.First(l => string.Equals(l.Function, function, StringComparison.Ordinal));
            string reason = "it relies on '" + cause.Promise.Text + "' in " + program.ShownName(function) + ", which is not proved";
            var mine = Enumerable.Range(0, first.Count)
                .Where(i => string.Equals(first[i].Obligation.Function, function, StringComparison.Ordinal))
                .ToList();
            if (unusable.Contains(function))
            {
                foreach (int i in mine)
                {
                    results.Add(Own(first[i].Obligation, unproved) || !settled[i].Proved ? first[i] : Lean(first[i], reason));
                }

                continue;
            }

            var retried = again.Where(r => string.Equals(r.Obligation.Function, function, StringComparison.Ordinal)).ToList();
            var failedBefore = mine.Where(i => !settled[i].Proved && !Own(first[i].Obligation, dropped)).Select(i => KeyOf(first[i].Obligation)).ToHashSet();
            var present = retried.Select(static r => KeyOf(r.Obligation)).ToHashSet();
            var failedNow = retried.Where(static r => !r.Proved).Select(static r => KeyOf(r.Obligation)).ToHashSet();
            foreach (int i in mine)
            {
                Obligation obligation = first[i].Obligation;
                if (Own(obligation, dropped))
                {
                    results.Add(unproved.Contains(obligation.Helper!) || !settled[i].Proved ? first[i] : Lean(first[i], reason));
                }
                else if (!present.Contains(KeyOf(obligation)))
                {
                    results.Add(settled[i].Proved ? Lean(first[i], reason) : first[i]);
                }
                else if (!settled[i].Proved && failedNow.Contains(KeyOf(obligation)))
                {
                    results.Add(first[i]);
                }
            }

            foreach (ObligationResult result in retried)
            {
                if (result.Proved)
                {
                    results.Add(result);
                }
                else if (!failedBefore.Contains(KeyOf(result.Obligation)))
                {
                    results.Add(Lean(result, reason));
                }
            }
        }

        return results;
    }

    private static bool Own(Obligation obligation, HashSet<string> helpers) =>
        obligation.Kind is ObligationKind.InvariantStart or ObligationKind.InvariantKept
        && obligation.Helper is { } helper && helpers.Contains(helper);

    private static Key KeyOf(Obligation obligation) =>
        new(obligation.Function, obligation.Kind, obligation.Helper, obligation.Span.Start, obligation.Span.Length);

    private static ObligationResult Lean(ObligationResult result, string reason) =>
        result with
        {
            Proved = false,
            Reason = reason,
            Certificate = null,
            CandidateProblem = null,
            Counterexample = null,
            ReliesOnUnproved = true,
        };
}
