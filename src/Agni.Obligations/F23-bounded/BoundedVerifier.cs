using System.Globalization;
using Agni.Core;
using Agni.Kernel;
using Agni.Kernel.Second;
using Agni.Prover;

namespace Agni.Obligations;

public sealed record BoundedFunction(string Name, bool LoopsCut, bool RecursionCut)
{
    public bool Complete => !LoopsCut && !RecursionCut;
}

public sealed record BoundedRun(VerificationReport Report, IReadOnlyDictionary<string, BoundedFunction> Functions, int Bound)
{
    internal ObligationSet? Set { get; init; }

    internal IReadOnlyList<(string Function, Obligation Cutoff)> Cutoffs { get; init; } = [];

    internal IReadOnlyDictionary<string, BoundedTally> Tallies { get; init; } = new Dictionary<string, BoundedTally>(StringComparer.Ordinal);

    internal ProofEffort Effort { get; init; } = ProofEffort.Full;

    internal bool HasOpenCutoffs { get; init; }

    public bool NeedsSolver =>
        HasOpenCutoffs || Report.Results.Any(static result => !result.Proved && result.Counterexample is null);
}

public static class BoundedVerifier
{
    public const int LargestBound = 1000;

    public const int MostReachChecks = 20;

    public const long MostFacts = 100_000;

    public const long MostFactText = 4_000_000;

    public const string TooMuchToProve = "following its loops and recursive calls that many times gives the prover more to check than its budget for one function; a smaller bound may work";

    public static BoundedRun Verify(CoreProgram program, int bound, CancellationToken cancellationToken) =>
        Verify(program, bound, null, null, cancellationToken);

    public static BoundedRun Verify(CoreProgram program, int bound, Action<ProofProgress>? progress, CancellationToken cancellationToken) =>
        Verify(program, bound, null, progress, cancellationToken);

    public static BoundedRun Verify(
        CoreProgram program, int bound, SolverBudget? solver, Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentOutOfRangeException.ThrowIfLessThan(bound, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bound, LargestBound);
        ProofEffort effort = solver is null ? ProofEffort.Full : ProofEffort.Full with { Account = new SolverAccount(solver) };
        return WalkAndProve(program, bound, effort, progress, replayed: null, cancellationToken);
    }

    public static BoundedRun VerifyAfterReplay(
        CoreProgram program, BoundedRun replayed, SolverBudget solver,
        Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(replayed);
        ArgumentNullException.ThrowIfNull(solver);
        program = ProofSteps.View(program);
        ProofEffort effort = ProofEffort.Full with { Account = new SolverAccount(solver) };
        return replayed.Set is { } set
            ? Prove(program, replayed.Bound, set, replayed.Cutoffs, replayed.Tallies, effort, progress, replayed.Report, cancellationToken)
            : WalkAndProve(program, replayed.Bound, effort, progress, replayed.Report, cancellationToken);
    }

    private static BoundedRun WalkAndProve(
        CoreProgram program, int bound, ProofEffort effort, Action<ProofProgress>? progress,
        VerificationReport? replayed, CancellationToken cancellationToken)
    {
        program = ProofSteps.View(program);
        var facts = new ProgramFacts(program, cancellationToken);
        var obligations = new List<Obligation>();
        var summaries = new List<FunctionSummary>();
        var cutoffs = new List<(string Function, Obligation Cutoff)>();
        var tallies = new Dictionary<string, BoundedTally>(StringComparer.Ordinal);
        var trusts = new List<ProofTrust>();
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        DatabaseUse databases = DatabaseUse.Of(program);
        foreach (CoreFunction function in tasks.WalkOrder(program.Functions))
        {
            if (CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name) || tasks.SkipsWalk(function.Name, summaries))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (databases.Uses(function.Name))
            {
                summaries.Add(new FunctionSummary(function.Name, null, Limits.DatabaseNotFollowed));
                continue;
            }

            bool split = BoundedTwins.SplitsLists(program, facts, function, bound);
            if (split)
            {
                obligations.AddRange(BoundedTwins.Walk(program, facts, function, bound, cancellationToken));
            }

            var tally = new BoundedTally();
            var walker = new Walker(program, facts, function) { Mode = new WalkMode { Bound = bound, Tally = tally, SkipTwins = split } };
            if (!walker.Walk())
            {
                summaries.Add(new FunctionSummary(function.Name, null, walker.WalkLimit));
                continue;
            }

            List<Obligation> all = [.. walker.Found, .. walker.Cutoffs];
            if (all.Sum(static o => (long)o.Assumptions.Count) > MostFacts
                || all.Sum(static o => o.Goal.Text.Length + o.Assumptions.Sum(static a => (long)a.Text.Length)) > MostFactText)
            {
                summaries.Add(new FunctionSummary(function.Name, null, TooMuchToProve));
                continue;
            }

            obligations.AddRange(walker.Found.Select(o => o with { Inputs = walker.Inputs }));
            cutoffs.AddRange(walker.Cutoffs.Select(c => (function.Name, c)));
            trusts.AddRange(walker.Trusts);
            tallies[function.Name] = tally;
            summaries.Add(new FunctionSummary(function.Name, Termination.Untracked(function), null));
        }

        List<FunctionSummary> tests = ObligationGenerator.TestCallers(program, facts, obligations, trusts);
        var set = new ObligationSet(obligations, summaries) { Tests = tests, Trusts = trusts };
        return Prove(program, bound, set, cutoffs, tallies, effort, progress, replayed, cancellationToken);
    }

    private static BoundedRun Prove(
        CoreProgram program,
        int bound,
        ObligationSet set,
        IReadOnlyList<(string Function, Obligation Cutoff)> cutoffs,
        IReadOnlyDictionary<string, BoundedTally> tallies,
        ProofEffort effort,
        Action<ProofProgress>? progress,
        VerificationReport? replayed,
        CancellationToken cancellationToken)
    {
        VerificationReport report = Verifier.ProveAll(program, set, effort, cancellationToken, progress, replayed: replayed);
        long work = report.ProofWork;
        var loopsLeft = new HashSet<string>(StringComparer.Ordinal);
        var tried = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach ((string name, Obligation cutoff) in cutoffs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (loopsLeft.Contains(name))
            {
                continue;
            }

            string key = cutoff.Goal.Text + "\n" + string.Join("\n", cutoff.Assumptions.Select(static a => a.Text));
            if (!tried.TryGetValue(key, out bool ends))
            {
                if (work > effort.FileWorkBudget)
                {
                    ends = false;
                }
                else
                {
                    (ObligationResult proved, long spent) = Verifier.ProveWithWork(cutoff, effort, cancellationToken);
                    work += spent;
                    ends = SecondCheckFailure(proved, effort) is null;
                }

                tried.Add(key, ends);
            }

            if (!ends)
            {
                loopsLeft.Add(name);
            }
        }

        if (effort.Account is { } account)
        {
            report = report with { SolverWork = account.Used, ProofWork = work };
        }
        else
        {
            report = report with { ProofWork = work };
        }

        var functions = new Dictionary<string, BoundedFunction>(StringComparer.Ordinal);
        foreach ((string name, BoundedTally tally) in tallies)
        {
            functions[name] = new BoundedFunction(name, loopsLeft.Contains(name) || tally.LoopCut, tally.RecursionCut);
        }

        return new BoundedRun(report, functions, bound)
        {
            Set = set,
            Cutoffs = cutoffs,
            Tallies = tallies,
            Effort = effort,
            HasOpenCutoffs = loopsLeft.Any(name => tallies.TryGetValue(name, out BoundedTally? tally) && !tally.LoopCut),
        };
    }

    public static VerificationReport Merge(CoreProgram program, VerificationReport plain, BoundedRun bounded)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(bounded);
        var promises = new List<PromiseVerdict>();
        var facts = new ProgramFacts(program);
        DatabaseUse databases = DatabaseUse.Of(program);
        foreach (PromiseVerdict before in plain.Promises)
        {
            PromiseVerdict? found = bounded.Report.Promises.FirstOrDefault(p => string.Equals(p.Function, before.Function, StringComparison.Ordinal)
                && p.IsTwin == before.IsTwin && p.Promise.Helper == before.Promise.Helper && p.Promise.Span == before.Promise.Span);
            if (before.Proved || before.IsBroken || found is null)
            {
                promises.Add(before);
                continue;
            }

            if (found.IsBroken)
            {
                promises.Add(found with { Reason = found.Reason + Within(bounded.Bound) });
                continue;
            }

            if (found.Reason.StartsWith(Limits.MayNotFinishValue, StringComparison.Ordinal))
            {
                promises.Add(before);
                continue;
            }

            List<ObligationResult> mine = [.. bounded.Report.Results.Where(r => string.Equals(r.Obligation.Helper, found.Promise.Helper, StringComparison.Ordinal)
                && (found.Promise.Kind == CorePromiseKind.Ensures
                    ? r.Obligation.Kind == (found.IsTwin ? ObligationKind.Twin : ObligationKind.Ensures) && string.Equals(r.Obligation.Function, found.Function, StringComparison.Ordinal)
                    : r.Obligation.Kind == ObligationKind.Requires))];
            bool allProved = mine.Count > 0 && mine.All(static r => r.Proved);
            if (!found.Proved && allProved && found.Reason.StartsWith(Limits.CalleeMayNotFinish, StringComparison.Ordinal))
            {
                if (CalleesFinish(program, found.Function, bounded, [.. plain.Results]))
                {
                    found = found with { Proved = true, Reason = Verifier.ProvedReason, SearchInputCount = null };
                }
                else if (Judged(mine.Select(static r => r.Obligation.Function), bounded) is null)
                {
                    promises.Add(before);
                    continue;
                }
            }

            if (!found.Proved && (!allProved || found.HasUntriedCall || Untried(found.Reason) || string.Equals(found.Reason, Limits.UncheckedCaller, StringComparison.Ordinal)
                || string.Equals(found.Reason, Limits.NoCaller, StringComparison.Ordinal)))
            {
                ObligationResult? failure = found.IsTwin && mine.Any(static r => r.Obligation.TwinListBound is not null)
                    ? mine.FirstOrDefault(static r => !r.Proved) : null;
                if (failure is not null)
                {
                    string why = failure.Reason;
                    if (before.SearchInputCount is not null && failure.SearchInputCount is not null)
                    {
                        int note = why.LastIndexOf("; a search also ran ", StringComparison.Ordinal);
                        if (note >= 0)
                        {
                            why = why[..note];
                        }
                    }

                    promises.Add(before with
                    {
                        Reason = before.Reason + WithBound(bounded.Bound, why),
                        SearchInputCount = before.SearchInputCount ?? failure.SearchInputCount,
                    });
                }
                else
                {
                    promises.Add(found.HasUntriedCall || Untried(found.Reason) ? before with { Reason = before.Reason + WithBound(bounded.Bound, found.Reason) } : before);
                }

                continue;
            }

            if (found.IsTwin && allProved && mine[0].Obligation.TwinListBound is { } listBound)
            {
                List<ObligationResult> comparisons = [.. mine.Where(static r => r.Obligation.TwinComparison)];
                promises.Add(Reachable(comparisons, bounded.Effort)
                    ? before with { Bound = bounded.Bound, Reason = BoundedTwins.Describe(listBound), SearchInputCount = null }
                    : before with { Reason = before.Reason + Unreached(bounded.Bound) });
                continue;
            }

            HashSet<string>? twinOwners = null;
            if (found.IsTwin && program.FindFunction(found.Function) is { } fast && TwinPromises.SimpleOf(program, fast) is { } simple)
            {
                twinOwners = Verifier.TwinSafetyFunctions(program, facts, fast, simple).Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
            }

            string? cut = Judged(twinOwners ?? mine.Select(static r => r.Obligation.Function), bounded);
            if (found.Proved && cut is null)
            {
                if (found.IsTwin && TwinPromotionFailure(program, mine, twinOwners, bounded) is { } failure)
                {
                    promises.Add(before with { Bound = bounded.Bound, Reason = failure + TwinNotRun, SearchInputCount = null });
                    continue;
                }

                promises.Add(found with { Reason = Verifier.ProvedReason, SearchInputCount = null });
                continue;
            }

            cut ??= Reason(bounded.Bound, loops: true, recursion: false);
            if (found.IsTwin)
            {
                cut = cut.Replace(CheckedWhenRun, TwinNotRun, StringComparison.Ordinal);
            }

            string reason = cut + (found.Proved ? string.Empty : "; " + found.Reason);
            promises.Add(Reachable(mine, bounded.Effort)
                ? before with { Bound = bounded.Bound, Reason = reason, SearchInputCount = found.Proved ? null : found.SearchInputCount }
                : before with { Reason = before.Reason + Unreached(bounded.Bound) });
        }

        var overflows = new List<OverflowVerdict>();
        foreach (OverflowVerdict before in plain.Overflows)
        {
            OverflowVerdict? found = bounded.Report.Overflows.FirstOrDefault(o => ReferenceEquals(o.Operation, before.Operation));
            if (found is null && !before.Proved && !before.IsBroken && databases.Uses(before.Function))
            {
                overflows.Add(before with { Reason = before.Reason + WithBound(bounded.Bound, Limits.DatabaseNotFollowed) });
            }
            else if (before.Proved || before.IsBroken || found is null)
            {
                overflows.Add(before);
            }
            else if (found.IsBroken)
            {
                overflows.Add(found with { Reason = found.Reason + Within(bounded.Bound) });
            }
            else if (!found.Proved)
            {
                overflows.Add(Untried(found.Reason) ? before with { Reason = before.Reason + WithBound(bounded.Bound, found.Reason) } : before);
            }
            else
            {
                List<ObligationResult> mine = [.. bounded.Report.Results.Where(r => ReferenceEquals(r.Obligation.Operation, found.Operation))];
                overflows.Add(Judged([found.Function], bounded) is not { } reason
                    ? found with { Reason = Verifier.ProvedReason, SearchInputCount = null }
                    : Reachable(mine, bounded.Effort) ? before with { Bound = bounded.Bound, Reason = reason, SearchInputCount = null }
                    : before with { Reason = before.Reason + Unreached(bounded.Bound) });
            }
        }

        var asserts = new List<AssertVerdict>();
        foreach (AssertVerdict before in plain.InnerChecks)
        {
            AssertVerdict? found = bounded.Report.InnerChecks.FirstOrDefault(a => ReferenceEquals(a.Check, before.Check)
                && string.Equals(a.Function, before.Function, StringComparison.Ordinal));
            if (before.Proved || before.IsBroken || found is null)
            {
                asserts.Add(before);
                continue;
            }

            if (found.IsBroken)
            {
                asserts.Add(found with { Reason = found.Reason + Within(bounded.Bound) });
                continue;
            }

            List<ObligationResult> mine = [.. bounded.Report.Results.Where(r => r.Obligation.Kind == ObligationKind.InnerCheck && r.Obligation.Test is null
                && ReferenceEquals(r.Obligation.Check, found.Check)
                && string.Equals(r.Obligation.Function, found.Function, StringComparison.Ordinal))];
            bool allProved = mine.Count > 0 && mine.All(static r => r.Proved);
            if (!found.Proved && (!allProved || Untried(found.Reason)))
            {
                asserts.Add(Untried(found.Reason) ? before with { Reason = before.Reason + WithBound(bounded.Bound, found.Reason) } : before);
                continue;
            }

            string? cut = Judged([found.Function], bounded);
            if (found.Proved && cut is null)
            {
                asserts.Add(found with { Reason = Verifier.ProvedReason, SearchInputCount = null });
                continue;
            }

            string reason = (cut ?? Reason(bounded.Bound, loops: true, recursion: false)) + (found.Proved ? string.Empty : "; " + found.Reason);
            asserts.Add(Reachable(mine, bounded.Effort)
                ? before with { Bound = bounded.Bound, Reason = reason, SearchInputCount = found.Proved ? null : found.SearchInputCount }
                : before with { Reason = before.Reason + Unreached(bounded.Bound) });
        }

        List<ObligationResult> results = [.. plain.Results, .. bounded.Report.Results.Where(static r => r.Counterexample is not null)];
        return new VerificationReport(promises, overflows, results)
        {
            Functions = plain.Functions,
            Loops = plain.Loops,
            ProofSteps = plain.ProofSteps,
            Asserts = [.. asserts.Where(static a => !a.Check.IsRangeFit && !a.Check.IsUnwrap && !a.Check.IsExitCode)],
            Unwraps = [.. asserts.Where(static a => a.Check.IsUnwrap)],
            ExitCodes = [.. asserts.Where(static a => a.Check.IsExitCode)],
            DotNetCalls = plain.DotNetCalls,
            RangeFits = [.. asserts.Where(static a => a.Check.IsRangeFit)],
            Keepers = KeeperVerdicts.Merge(plain.Keepers, bounded, owners => Judged(owners, bounded), mine => Reachable(mine, bounded.Effort), Untried, bounded.Bound),
            SolverWork = plain.SolverWork + (bounded.Effort.Account?.Used ?? bounded.Report.SolverWork),
        };
    }

    private static string? TwinPromotionFailure(CoreProgram program, List<ObligationResult> comparisons, HashSet<string>? owners, BoundedRun bounded)
    {
        if (comparisons.Count == 0 || owners is null)
        {
            return "the second checker has no complete twin evidence to check";
        }

        Func<CoreProof, string?>? dependencies = null;
        foreach (ObligationResult comparison in comparisons)
        {
            if (CheckEvidence(comparison) is { } failure)
            {
                return "the second checker could not accept a twin comparison certificate: " + failure;
            }
        }

        foreach (ObligationResult safety in bounded.Report.Results)
        {
            if (owners.Contains(safety.Obligation.Function) && Verifier.IsTwinSafety(safety.Obligation)
                && CheckEvidence(safety) is { } failure)
            {
                return "the second checker could not accept a twin safety certificate: " + failure;
            }
        }

        return null;

        string? CheckEvidence(ObligationResult result)
        {
            if (SecondCheckFailure(result, bounded.Effort) is { } failure)
            {
                return failure;
            }

            if (result.Obligation.ReliesOn.Count == 0)
            {
                return null;
            }

            if (bounded.Set is not { } set)
            {
                return "its supporting proof steps are unavailable";
            }

            dependencies ??= ProofSteps.CheckDependencies(program, set, bounded.Report.Results,
                supporting => SecondCheckFailure(supporting, bounded.Effort));
            foreach (CoreProof step in result.Obligation.ReliesOn)
            {
                if (dependencies(step) is { } weak)
                {
                    return "a supporting proof step failed: " + weak;
                }
            }

            return null;
        }
    }

    private static string? SecondCheckFailure(ObligationResult result, ProofEffort effort)
    {
        if (result is not { Proved: true, Certificate: { } certificate })
        {
            return "no proved certificate is available";
        }

        Obligation obligation = result.Obligation;
        SecondResult checkedProof = SecondChecker.Check(obligation.Goal.Text, [.. obligation.Assumptions.Select(static a => a.Text)],
            certificate, effort.StepBudget);
        return checkedProof.Accepted ? null : checkedProof.Reason;
    }

    private static bool CalleesFinish(CoreProgram program, string function, BoundedRun bounded, List<ObligationResult> results)
    {
        if (program.FindFunction(function) is not { } caller || Termination.Untracked(caller) is not null)
        {
            return false;
        }

        var facts = new ProgramFacts(program);
        var none = new Dictionary<string, FunctionSummary>(StringComparer.Ordinal);
        return facts.MayNotFinish(function, callee =>
            callee.Library is null && bounded.Functions.TryGetValue(callee.Name, out BoundedFunction? walked)
                ? walked.Complete && Termination.Untracked(callee) is null
                : Verifier.Finishes(program, facts, none, callee, results)) is null;
    }

    private static bool Untried(string reason) =>
        string.Equals(reason, TooMuchToProve, StringComparison.Ordinal) || string.Equals(reason, Limits.TooManyPaths, StringComparison.Ordinal)
        || string.Equals(reason, Verifier.FileBudgetUsed, StringComparison.Ordinal)
        || string.Equals(reason, Limits.DatabaseNotFollowed, StringComparison.Ordinal);

    internal static string WithBound(int bound, string reason) =>
        "; with --bounded " + bound.ToString(CultureInfo.InvariantCulture) + ": " + reason;

    private static bool Reachable(List<ObligationResult> results, ProofEffort effort)
    {
        foreach (ObligationResult result in results.Take(MostReachChecks))
        {
            if (!Verifier.Prove(result.Obligation with { Goal = Formula.False }, effort, CancellationToken.None).Proved)
            {
                return true;
            }
        }

        return results.Count > MostReachChecks;
    }

    internal static string Unreached(int bound) =>
        "; following loops up to " + bound.ToString(CultureInfo.InvariantCulture) + " times and recursive calls up to "
        + bound.ToString(CultureInfo.InvariantCulture) + " deep reached it with no input at all, so the bound says nothing about it; a larger bound may";

    internal static string Within(int bound) =>
        " (found while following loops and recursive calls up to " + bound.ToString(CultureInfo.InvariantCulture) + " times)";

    private static string? Judged(IEnumerable<string> owners, BoundedRun bounded)
    {
        bool loops = false;
        bool recursion = false;
        foreach (string owner in owners.Distinct(StringComparer.Ordinal))
        {
            if (!bounded.Functions.TryGetValue(owner, out BoundedFunction? function))
            {
                loops = true;
                recursion = true;
                continue;
            }

            loops |= function.LoopsCut;
            recursion |= function.RecursionCut;
        }

        return loops || recursion ? Reason(bounded.Bound, loops, recursion) : null;
    }

    public static string Reason(int bound, bool loops, bool recursion)
    {
        string n = bound.ToString(CultureInfo.InvariantCulture);
        string what = (loops, recursion) switch
        {
            (true, true) => "each loop runs at most " + n + " times and recursive calls nest at most " + n + " deep",
            (false, true) => "recursive calls nest at most " + n + " deep",
            _ => "each loop runs at most " + n + " times",
        };
        return "no input breaks it while " + what + "; beyond that bound it is not proved" + CheckedWhenRun;
    }

    private const string CheckedWhenRun = ", and it is still checked when the program runs";

    private const string TwinNotRun = "; the two versions are not compared while the program runs";
}
