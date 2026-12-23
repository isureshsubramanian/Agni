using Agni.Core;

namespace Agni.Obligations;

public sealed record KeeperVerdict(string Function, CoreCheck Check, bool Proved, string Reason)
{
    public int? SearchInputCount { get; init; }

    public Counterexample? Counterexample { get; init; }

    public int? Bound { get; init; }

    public bool IsBounded => Bound is not null && !Proved && Counterexample is null;

    public bool IsBroken => Counterexample is not null;

    public bool AtMaking => Check.Kind == CoreCheckKind.KeeperMade;

    public string Keeper => Check.Promiser;

    public string Shown => (AtMaking ? "a new " + Check.Promiser : "a visit to " + Check.Promiser) + " keeps " + Check.Description;
}

public static class KeeperVerdicts
{
    public static bool IsKeeperCheck(CoreCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.Kind is CoreCheckKind.KeeperMade or CoreCheckKind.KeeperVisitEnd;
    }

    public static IEnumerable<CoreCheck> ChecksOf(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return CoreWalk.Statements(function.Body).OfType<CoreCheck>().Where(IsKeeperCheck);
    }

    internal static List<KeeperVerdict> Judge(
        CoreProgram program, IReadOnlyList<FunctionSummary> functions, IReadOnlyList<ObligationResult> results, IReadOnlyList<LoopVerdict> loops, IReadOnlySet<string>? only, CancellationToken cancellationToken = default)
    {
        var verdicts = new List<KeeperVerdict>();
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CoreWalk.IsPromiseHelper(function.Name) || !summaries.TryGetValue(function.Name, out FunctionSummary? summary)
                || !Verifier.IsNamedOrLifted(function.Name, only))
            {
                continue;
            }

            foreach (CoreCheck check in ChecksOf(function))
            {
                cancellationToken.ThrowIfCancellationRequested();
                verdicts.Add(One(program, function, check, summary, results, loops));
            }
        }

        return verdicts;
    }

    private static KeeperVerdict One(
        CoreProgram program, CoreFunction function, CoreCheck check, FunctionSummary summary, IReadOnlyList<ObligationResult> results, IReadOnlyList<LoopVerdict> loops)
    {
        if (summary.TooComplex is { } crowded)
        {
            return new KeeperVerdict(function.Name, check, false, crowded);
        }

        var mine = results.Where(r => r.Obligation.Kind == ObligationKind.KeeperInvariant && r.Obligation.Test is null
            && ReferenceEquals(r.Obligation.Check, check)
            && string.Equals(r.Obligation.Function, function.Name, StringComparison.Ordinal)).ToList();
        if (mine.Count == 0)
        {
            return new KeeperVerdict(function.Name, check, false, LoopVerdicts.NotReached);
        }

        if (mine.FirstOrDefault(static r => r.Counterexample is not null) is { } broken)
        {
            Counterexample found = broken.Counterexample!;
            return new KeeperVerdict(function.Name, check, false, "it fails " + (found.FixedCall ? "when " + found.CalledText + " is run" : "when run with " + found.Shown))
            {
                Counterexample = found,
            };
        }

        if ((mine.FirstOrDefault(static r => !r.Proved && !r.ReliesOnUnproved) ?? mine.FirstOrDefault(static r => !r.Proved)) is { } failed)
        {
            return new KeeperVerdict(function.Name, check, false, failed.Reason) { SearchInputCount = failed.SearchInputCount };
        }

        LoopVerdict? weak = loops.FirstOrDefault(l => l.Promise.IsInvariant && !l.Proved && !l.OthersRetried
            && string.Equals(l.Function, function.Name, StringComparison.Ordinal));
        return weak is null
            ? new KeeperVerdict(function.Name, check, true, Verifier.ProvedReason)
            : new KeeperVerdict(function.Name, check, false, "it relies on '" + weak.Promise.Text + "' in " + program.ShownName(weak.Function) + ", which is not proved");
    }

    internal static List<KeeperVerdict> Merge(IReadOnlyList<KeeperVerdict> plain, BoundedRun bounded, Func<IEnumerable<string>, string?> judged, Func<List<ObligationResult>, bool> reachable, Func<string, bool> untried, int bound)
    {
        var merged = new List<KeeperVerdict>();
        foreach (KeeperVerdict before in plain)
        {
            KeeperVerdict? found = bounded.Report.Keepers.FirstOrDefault(k => ReferenceEquals(k.Check, before.Check)
                && string.Equals(k.Function, before.Function, StringComparison.Ordinal));
            if (before.Proved || before.IsBroken || found is null)
            {
                merged.Add(before);
                continue;
            }

            if (found.IsBroken)
            {
                merged.Add(found with { Reason = found.Reason + BoundedVerifier.Within(bound) });
                continue;
            }

            List<ObligationResult> mine = [.. bounded.Report.Results.Where(r => r.Obligation.Kind == ObligationKind.KeeperInvariant && r.Obligation.Test is null
                && ReferenceEquals(r.Obligation.Check, found.Check)
                && string.Equals(r.Obligation.Function, found.Function, StringComparison.Ordinal))];
            bool allProved = mine.Count > 0 && mine.All(static r => r.Proved);
            if (!found.Proved && (!allProved || untried(found.Reason)))
            {
                merged.Add(untried(found.Reason) ? before with { Reason = before.Reason + BoundedVerifier.WithBound(bound, found.Reason) } : before);
                continue;
            }

            string? cut = judged([found.Function]);
            if (found.Proved && cut is null)
            {
                merged.Add(found with { Reason = Verifier.ProvedReason, SearchInputCount = null });
                continue;
            }

            string reason = (cut ?? BoundedVerifier.Reason(bound, loops: true, recursion: false)) + (found.Proved ? string.Empty : "; " + found.Reason);
            merged.Add(reachable(mine)
                ? before with { Bound = bound, Reason = reason, SearchInputCount = found.Proved ? null : found.SearchInputCount }
                : before with { Reason = before.Reason + BoundedVerifier.Unreached(bound) });
        }

        return merged;
    }

    public static CoreProgram MarkProved(CoreProgram program, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        var droppable = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            if (function.IsPublic)
            {
                continue;
            }

            var requires = report.Promises.Where(p => string.Equals(p.Function, function.Name, StringComparison.Ordinal) && p.Promise.Kind == CorePromiseKind.Requires).ToList();
            if (function.Promises.Count(static p => p.Kind == CorePromiseKind.Requires) == requires.Count
                && requires.All(static p => p.Proved && !p.IsBounded && !p.IsBroken && !p.NoCaller))
            {
                droppable.Add(function.Name);
            }
        }

        var proved = new HashSet<CoreCheck>(
            report.Keepers.Where(k => k.Proved && !k.IsBounded && !k.IsBroken && droppable.Contains(k.Function)).Select(static k => k.Check),
            ReferenceEqualityComparer.Instance);
        if (proved.Count == 0)
        {
            return program;
        }

        return program with
        {
            Functions = [.. program.Functions.Select(f => ChecksOf(f).Any(proved.Contains) ? f with { Body = Marked(f.Body, proved) } : f)],
        };
    }

    private static List<CoreStatement> Marked(IReadOnlyList<CoreStatement> statements, HashSet<CoreCheck> proved) =>
        [.. statements.Select(statement => statement switch
        {
            CoreCheck check when proved.Contains(check) => check with { Proved = true },
            CoreIf choice => choice with { Then = Marked(choice.Then, proved), Else = Marked(choice.Else, proved) },
            CoreLoop loop => loop with { Before = Marked(loop.Before, proved), Body = Marked(loop.Body, proved), Next = Marked(loop.Next, proved) },
            CoreSequenceLoop loop => loop with { Before = Marked(loop.Before, proved), Body = Marked(loop.Body, proved) },
            _ => statement,
        })];
}
