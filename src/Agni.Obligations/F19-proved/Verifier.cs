using System.Globalization;
using Agni.Cache;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Kernel;
using Agni.Kernel.Second;
using Agni.Prover;

namespace Agni.Obligations;

public sealed record ObligationResult(Obligation Obligation, bool Proved, string Reason, string? Certificate)
{
    public int? SearchInputCount { get; init; }

    public Candidate? Candidate { get; init; }

    public string? CandidateProblem { get; init; }

    public Counterexample? Counterexample { get; init; }

    public bool ReliesOnUnproved { get; init; }

    public string? UnaidedReason { get; init; }
}

public sealed record PromiseVerdict(string Function, CorePromise Promise, bool Proved, string Reason)
{
    public int? SearchInputCount { get; init; }

    public bool IsTwin { get; init; }

    public Counterexample? Counterexample { get; init; }

    public int? Bound { get; init; }

    public bool IsBounded => Bound is not null && !Proved && Counterexample is null;

    public bool IsBroken => Counterexample is not null;

    public bool NoCaller { get; init; }

    internal bool HasUntriedCall { get; init; }
}

public sealed record OverflowVerdict(string Function, CorePrimitive Operation, bool Proved, string Reason)
{
    public int? SearchInputCount { get; init; }

    public Counterexample? Counterexample { get; init; }

    public int? Bound { get; init; }

    public bool IsBounded => Bound is not null && !Proved && Counterexample is null;

    public bool IsBroken => Counterexample is not null;
}

public sealed record AssertVerdict(string Function, CoreCheck Check, bool Proved, string Reason)
{
    public int? SearchInputCount { get; init; }

    public Counterexample? Counterexample { get; init; }

    public int? Bound { get; init; }

    public bool IsBounded => Bound is not null && !Proved && Counterexample is null;

    public bool IsBroken => Counterexample is not null;
}

public sealed record DotNetCallVerdict(string Function, CoreForeignCall Call, string Reason);

public sealed record VerificationReport(
    IReadOnlyList<PromiseVerdict> Promises,
    IReadOnlyList<OverflowVerdict> Overflows,
    IReadOnlyList<ObligationResult> Results)
{
    public bool AllProved =>
        Promises.All(static p => p.Proved && !p.IsBroken && !p.IsBounded && !p.NoCaller)
            && Loops.All(static l => l.Proved)
            && Overflows.All(static o => o.Proved && !o.IsBroken && !o.IsBounded)
            && RangeFits.All(static a => a.Proved && !a.IsBroken && !a.IsBounded)
            && Asserts.All(static a => a.Proved && !a.IsBroken && !a.IsBounded)
            && Unwraps.All(static a => a.Proved && !a.IsBroken && !a.IsBounded)
            && ExitCodes.All(static a => a.Proved && !a.IsBroken && !a.IsBounded)
            && DotNetCalls.Count == 0
            && Keepers.All(static k => k.Proved && !k.IsBroken && !k.IsBounded);

    public long SolverWork { get; init; }

    public long ProofWork { get; init; }

    public long TotalWork => ProofWork + SolverWork;

    public IReadOnlySet<string>? OnlyFunctions { get; init; }

    public IReadOnlyList<FunctionSummary> Functions { get; init; } = [];
    public IReadOnlyList<LoopVerdict> Loops { get; init; } = [];

    public IReadOnlyList<FunctionSummary> Tests { get; init; } = [];

    public IReadOnlyList<ProofStepVerdict> ProofSteps { get; init; } = [];

    public IReadOnlyList<AssertVerdict> Asserts { get; init; } = [];

    public IReadOnlyList<AssertVerdict> RangeFits { get; init; } = [];

    public IReadOnlyList<AssertVerdict> Unwraps { get; init; } = [];

    public IReadOnlyList<AssertVerdict> ExitCodes { get; init; } = [];

    public IReadOnlyList<DotNetCallVerdict> DotNetCalls { get; init; } = [];

    public IEnumerable<AssertVerdict> InnerChecks => Asserts.Concat(RangeFits).Concat(Unwraps).Concat(ExitCodes);

    public IReadOnlyList<KeeperVerdict> Keepers { get; init; } = [];

    public IReadOnlySet<CoreExpression> ProvedSafe
    {
        get
        {
            var safe = new HashSet<CoreExpression>(ReferenceEqualityComparer.Instance);
            foreach (OverflowVerdict overflow in Overflows)
            {
                if (overflow.Proved && overflow.Operation.Operation is CoreOperation.AddInt or CoreOperation.SubtractInt
                    or CoreOperation.MultiplyInt or CoreOperation.NegateInt or CoreOperation.DivideInt
                    or CoreOperation.ShiftLeft or CoreOperation.ShiftRight or CoreOperation.RoundToInt)
                {
                    safe.Add(overflow.Operation);
                }
            }

            foreach (var increment in Results.Where(static r => r.Obligation.Operation is { IsLoopIncrement: true })
                .GroupBy<ObligationResult, CorePrimitive>(static r => r.Obligation.Operation!, ReferenceEqualityComparer.Instance))
            {
                if (increment.All(static r => r.Proved))
                {
                    safe.Add(increment.Key);
                }
            }

            return safe;
        }
    }
}

public sealed record ProofProgress(int Done, int Total)
{
    public bool Solving { get; init; }
}

public sealed record VerifyOptions
{
    public static VerifyOptions Default { get; } = new();

    public IReadOnlySet<string>? OnlyFunctions { get; init; }

    public long FileWorkBudget { get; init; } = Verifier.FileWorkBudget;

    public ICertificateStore? CertificateStore { get; init; }

    public int OrderSeed { get; init; }
}

internal sealed record ProofEffort(int StepBudget, long WorkBudget, long FileWorkBudget, bool ForBuild)
{
    public static ProofEffort Full { get; } = new(ProofKernel.DefaultStepBudget, AutoProver.DefaultWorkBudget, Verifier.FileWorkBudget, ForBuild: false);

    public SolverAccount? Account { get; init; }

    public ICertificateStore? CertificateStore { get; init; }

    public int OrderSeed { get; init; }

    public static ProofEffort Build { get; } = new(Verifier.BuildStepBudget, Verifier.BuildWorkBudget, Verifier.BuildFileWorkBudget, ForBuild: true);
}

public static partial class Verifier
{
    public const string ProvedReason = "proved";

    public const long FileWorkBudget = 50_000_000;

    public const string FileBudgetUsed = "the proof budget for this file was used up before this was tried";

    public const int BuildStepBudget = 20_000;

    public const long BuildWorkBudget = 50_000;

    public const long BuildFileWorkBudget = 400_000;

    public const string CannotHold = "the prover found a case it could not rule out";

    public static VerificationReport Verify(CoreProgram program, CancellationToken cancellationToken) =>
        Verify(program, (Action<ProofProgress>?)null, cancellationToken);

    public static VerificationReport Verify(CoreProgram program, int orderSeed, CancellationToken cancellationToken) =>
        Verify(program, new VerifyOptions { OrderSeed = orderSeed }, null, cancellationToken);

    public static VerificationReport Verify(CoreProgram program, IReadOnlySet<string> onlyFunctions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onlyFunctions);
        return Verify(program, new VerifyOptions { OnlyFunctions = onlyFunctions }, null, cancellationToken);
    }

    public static VerificationReport Verify(CoreProgram program, VerifyOptions options, CancellationToken cancellationToken) =>
        Verify(program, options, null, cancellationToken);

    public static VerificationReport Verify(CoreProgram program, VerifyOptions options, Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(options);
        program = Obligations.ProofSteps.View(program);
        ProofEffort effort = ProofEffort.Full with { FileWorkBudget = options.FileWorkBudget, OrderSeed = options.OrderSeed, CertificateStore = options.CertificateStore };
        return ProveAll(program, RangeHints.Generate(program, effort, null, options.OnlyFunctions, cancellationToken), effort, cancellationToken, progress, retry: true, onlyFunctions: options.OnlyFunctions);
    }

    public static VerificationReport Verify(CoreProgram program, Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        program = Obligations.ProofSteps.View(program);
        ProofEffort effort = ProofEffort.Full;
        return ProveAll(program, RangeHints.Generate(program, effort, null, cancellationToken), effort, cancellationToken, progress, retry: true);
    }

    public static VerificationReport VerifyAfterReplay(
        CoreProgram program, VerificationReport replayed, SolverBudget solver,
        Action<ProofProgress>? progress, CancellationToken cancellationToken) =>
        VerifyAfterReplay(program, replayed, solver, VerifyOptions.Default, progress, cancellationToken);

    public static VerificationReport VerifyAfterReplay(
        CoreProgram program, VerificationReport replayed, SolverBudget solver, VerifyOptions options,
        Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(replayed);
        ArgumentNullException.ThrowIfNull(solver);
        ArgumentNullException.ThrowIfNull(options);
        program = Obligations.ProofSteps.View(program);
        var effort = ProofEffort.Full with { FileWorkBudget = options.FileWorkBudget, Account = new SolverAccount(solver), OrderSeed = options.OrderSeed, CertificateStore = options.CertificateStore };
        return ProveAll(program, RangeHints.Generate(program, effort, null, options.OnlyFunctions, cancellationToken), effort, cancellationToken,
            progress, retry: true, replayed, options.OnlyFunctions);
    }

    public static VerificationReport VerifyForBuild(CoreProgram program, CancellationToken cancellationToken) =>
        VerifyForBuild(program, null, cancellationToken);

    public static VerificationReport VerifyForBuild(CoreProgram program, ICertificateStore? certificateStore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        program = Obligations.ProofSteps.View(program);
        ProofEffort effort = ProofEffort.Build with { CertificateStore = certificateStore };
        return ProveAll(program, RangeHints.Generate(program, effort, null, cancellationToken), effort, cancellationToken, retry: true);
    }

    public static VerificationReport ProveAll(CoreProgram program, ObligationSet set, int stepBudget, CancellationToken cancellationToken) =>
        ProveAll(program, set, stepBudget, 0, cancellationToken);

    public static VerificationReport ProveAll(
        CoreProgram program, ObligationSet set, int stepBudget, int orderSeed, CancellationToken cancellationToken,
        long fileWorkBudget = FileWorkBudget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileWorkBudget);
        return ProveAll(program, set, ProofEffort.Full with
        {
            StepBudget = stepBudget,
            OrderSeed = orderSeed,
            FileWorkBudget = fileWorkBudget,
        }, cancellationToken);
    }

    internal static VerificationReport ProveAll(CoreProgram program, ObligationSet set, ProofEffort effort, CancellationToken cancellationToken, Action<ProofProgress>? progress = null, bool retry = false, VerificationReport? replayed = null, IReadOnlySet<string>? onlyFunctions = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(set);
        program = Obligations.ProofSteps.View(program);
        set = WithEveryFunction(program, set, onlyFunctions, cancellationToken);
        var cache = new Dictionary<string, ObligationResult>(StringComparer.Ordinal);
        Dictionary<CacheKey, CachedProof>? pending = effort.CertificateStore is null ? null : new();
        var broken = replayed?.Results.Where(static result => result.Counterexample is not null).ToLookup(static result => Site(result.Obligation));
        long work = set.HintWork;
        List<ObligationResult> results = Run(set.Obligations, progress);
        HashSet<string> retried = new(StringComparer.Ordinal);
        if (retry)
        {
            InvariantRetry.Outcome outcome = InvariantRetry.Run(program, set, results, again => Run(again, null), effort, cancellationToken);
            (set, results, retried) = (outcome.Set, outcome.Results, outcome.Retried);
        }

        List<ObligationResult> leaned = PromiseLines.Run(program, set, results, again => Run(again, null), cancellationToken);
        if (!ReferenceEquals(leaned, results))
        {
            results = leaned;
            set = set with { Obligations = [.. results.Select(static r => r.Obligation)] };
        }

        (results, List<ProofStepVerdict> steps) = Obligations.ProofSteps.Settle(program, set, results, alone => Run([alone], null)[0], cancellationToken);
        if (pending is { Count: > 0 } && effort.CertificateStore is { } store)
        {
            foreach (ObligationResult result in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result is { Proved: true, Certificate: { } certificate } && ReusableKey(result.Obligation, effort) is { } key
                    && pending.TryGetValue(key, out CachedProof? fresh) && string.Equals(fresh.Certificate, certificate, StringComparison.Ordinal))
                {
                    store.Write(key, fresh.Encode());
                    pending.Remove(key);
                }
            }
        }

        List<LoopVerdict> allLoops = [.. LoopVerdicts.Judge(program, set, results, cancellationToken).Select(l => retried.Contains(l.Function) ? l with { OthersRetried = true } : l)];
        results = KeeperVerdicts.Settle(program, results, () => Promises(program, set.Functions, set.Tests, results, allLoops, null, cancellationToken), alone => Run([alone], null)[0], cancellationToken);
        List<LoopVerdict> shownLoops = onlyFunctions is null ? allLoops : [.. allLoops.Where(l => IsNamedOrLifted(l.Function, onlyFunctions))];
        List<ProofStepVerdict> shownSteps = onlyFunctions is null ? steps : [.. steps.Where(s => IsNamedOrLifted(s.Function, onlyFunctions))];
        return new VerificationReport(Promises(program, set.Functions, set.Tests, results, allLoops, onlyFunctions, cancellationToken), Overflows(program, set.Functions, results, onlyFunctions, cancellationToken), results)
        {
            Functions = set.Functions,
            Loops = shownLoops,
            Tests = set.Tests,
            ProofSteps = shownSteps,
            Asserts = Checks(program, set.Functions, results, allLoops, onlyFunctions, CheckGroup.Asserts, cancellationToken),
            RangeFits = Checks(program, set.Functions.Concat(TestCheckSummaries(set.Tests)), results, allLoops, onlyFunctions, CheckGroup.RangeFits, cancellationToken),
            Unwraps = Checks(program, set.Functions, results, allLoops, onlyFunctions, CheckGroup.Unwraps, cancellationToken),
            ExitCodes = Checks(program, set.Functions, results, allLoops, onlyFunctions, CheckGroup.ExitCodes, cancellationToken),
            DotNetCalls = DotNetCalls(program, set.Functions, results, onlyFunctions, cancellationToken),
            Keepers = KeeperVerdicts.Judge(program, set.Functions, results, allLoops, onlyFunctions, cancellationToken),
            ProofWork = work,
            SolverWork = effort.Account?.Used ?? 0,
            OnlyFunctions = onlyFunctions,
        };

        List<ObligationResult> Run(IReadOnlyList<Obligation> obligations, Action<ProofProgress>? report)
        {
            var found = new ObligationResult?[obligations.Count];
            List<int> order = [.. ProofOrder.Indices(obligations.Count, effort.OrderSeed).OrderBy(i => obligations[i].ComesLast).ThenBy(i => obligations[i].Check is { IsExitCode: true })];
            int completed = 0;
            try
            {
                foreach (int index in order)
                {
                    Obligation obligation = obligations[index];
                    cancellationToken.ThrowIfCancellationRequested();
                    string key = ProofKey(obligation);
                    if (broken?[Site(obligation)].FirstOrDefault(result => string.Equals(ProofKey(result.Obligation), key, StringComparison.Ordinal)) is { } replayedBreak)
                    {
                        found[index] = replayedBreak with { Obligation = obligation };
                        completed++;
                        report?.Invoke(new ProofProgress(completed, obligations.Count));
                        continue;
                    }

                    if (!cache.TryGetValue(key, out ObligationResult? known))
                    {
                        if (Skipped(obligation, effort) is { } reason)
                        {
                            known = new ObligationResult(obligation, false, reason, null);
                        }
                        else if (effort.FileWorkBudget <= 0 || work > effort.FileWorkBudget)
                        {
                            known = new ObligationResult(obligation, false, FileBudgetUsed, null);
                        }
                        else
                        {
                            if (effort.Account is { } account)
                            {
                                int done = completed;
                                account.Starting = report is null ? null : () => report(new ProofProgress(done, obligations.Count) { Solving = true });
                            }

                            (known, long spent) = Attempt(obligation, effort, cancellationToken, program, pending);
                            work += spent;
                        }

                        cache.Add(key, known);
                    }

                    found[index] = known with { Obligation = obligation };
                    completed++;
                    report?.Invoke(new ProofProgress(completed, obligations.Count));
                }
            }
            finally
            {
                if (effort.Account is { } doneAccount)
                {
                    doneAccount.Starting = null;
                }
            }

            return [.. found.Select(static r => r!)];
        }

        static string ProofKey(Obligation obligation) =>
            (obligation.ScreenInputs.Count > 0 ? obligation.Helper : null) + "\n"
            + obligation.Limitation + "\n" + obligation.Goal.Text + "\n" + string.Join("\n", obligation.Assumptions.Select(static a => a.Text));

        static (string, ObligationKind, TextSpan, string?, string?) Site(Obligation obligation) =>
            (obligation.Function, obligation.Kind, obligation.Span, obligation.Test,
                obligation.Check is { IsRangeFit: true, Condition: CoreCall rule } ? rule.Function : null);
    }

    public static VerificationReport Rebuild(CoreProgram program, VerificationReport report, IReadOnlyList<ObligationResult> results) =>
        RebuildReport(program, report, results, CancellationToken.None);

    public static VerificationReport RebuildReport(CoreProgram program, VerificationReport report, IReadOnlyList<ObligationResult> results, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(results);
        program = Obligations.ProofSteps.View(program);
        List<ObligationResult> all = [.. results];
        IReadOnlySet<string>? only = report.OnlyFunctions;
        return new VerificationReport(Promises(program, report.Functions, report.Tests, all, [.. report.Loops], only, cancellationToken), Overflows(program, report.Functions, all, only, cancellationToken), all)
        {
            Functions = report.Functions,
            Loops = report.Loops,
            Tests = report.Tests,
            ProofSteps = report.ProofSteps,
            Asserts = Checks(program, report.Functions, all, report.Loops, only, CheckGroup.Asserts, cancellationToken),
            RangeFits = Checks(program, report.Functions.Concat(TestCheckSummaries(report.Tests)), all, report.Loops, only, CheckGroup.RangeFits, cancellationToken),
            Unwraps = Checks(program, report.Functions, all, report.Loops, only, CheckGroup.Unwraps, cancellationToken),
            ExitCodes = Checks(program, report.Functions, all, report.Loops, only, CheckGroup.ExitCodes, cancellationToken),
            DotNetCalls = DotNetCalls(program, report.Functions, all, only, cancellationToken),
            Keepers = KeeperVerdicts.Judge(program, report.Functions, all, report.Loops, only, cancellationToken),
            ProofWork = report.ProofWork,
            SolverWork = report.SolverWork,
            OnlyFunctions = only,
        };
    }

    public static ObligationResult Prove(Obligation obligation, int stepBudget) =>
        Prove(obligation, stepBudget, 0);

    public static ObligationResult Prove(Obligation obligation, int stepBudget, int orderSeed) =>
        Attempt(obligation, ProofEffort.Full with { StepBudget = stepBudget, OrderSeed = orderSeed }, CancellationToken.None).Result;

    public static ObligationResult Prove(Obligation obligation, int stepBudget, ICertificateStore? certificateStore, int orderSeed = 0) =>
        Attempt(obligation, ProofEffort.Full with { StepBudget = stepBudget, OrderSeed = orderSeed, CertificateStore = certificateStore }, CancellationToken.None).Result;

    internal static ObligationResult Prove(Obligation obligation, ProofEffort effort, CancellationToken cancellationToken) =>
        ProveWithWork(obligation, effort, cancellationToken).Result;

    internal static (ObligationResult Result, long Work) ProveWithWork(Obligation obligation, ProofEffort effort, CancellationToken cancellationToken) =>
        Skipped(obligation, effort) is { } reason
            ? (new ObligationResult(obligation, false, reason, null), 0)
            : Attempt(obligation, effort, cancellationToken);

    public static bool IsNamedOrLifted(string functionName, IReadOnlySet<string>? onlyFunctions)
    {
        if (onlyFunctions is null)
        {
            return true;
        }

        string current = functionName;
        while (true)
        {
            if (onlyFunctions.Contains(current))
            {
                return true;
            }

            int mark = current.LastIndexOf('$');
            if (!current.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal) || mark <= LiftedFunctions.Prefix.Length)
            {
                return false;
            }

            current = current[LiftedFunctions.Prefix.Length..mark];
        }
    }

    private static string? Skipped(Obligation obligation, ProofEffort effort)
    {
        if (effort.ForBuild && obligation.Operation is null && obligation.Kind != ObligationKind.KeeperInvariant
            && obligation.Limitation is not (Limits.NonLinear or Limits.TwoProducts))
        {
            return obligation.Limitation ?? CannotHold;
        }

        return obligation.Beyond && (effort.ForBuild || (obligation.Inputs.Count == 0 && obligation.Test is null))
            ? obligation.Limitation ?? CannotHold
            : null;
    }

    private static (ObligationResult Result, long Work) Attempt(Obligation obligation, ProofEffort effort, CancellationToken cancellationToken,
        CoreProgram? program = null, Dictionary<CacheKey, CachedProof>? pending = null)
    {
        ArgumentNullException.ThrowIfNull(obligation);
        return ProveFresh(obligation, effort, program, cancellationToken, pending);
    }

    private static CacheKey CertificateKey(Obligation obligation, ProofEffort effort)
    {
        ProofEffort full = ProofEffort.Full;
        string? profile = effort.StepBudget == full.StepBudget && effort.WorkBudget == full.WorkBudget && effort.OrderSeed == 0
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"steps {effort.StepBudget}; work {effort.WorkBudget}; order {effort.OrderSeed}");
        return CacheKey.Of(obligation.Goal.Text, [.. obligation.Assumptions.Select(static a => a.Text)], profile);
    }

    private static CacheKey? ReusableKey(Obligation obligation, ProofEffort effort)
    {
        if (effort.CertificateStore is null)
        {
            return null;
        }

        try
        {
            return CertificateKey(obligation, effort);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (ObligationResult Result, long Work)? Reuse(Obligation obligation, ProofEffort effort, CacheKey? key, CancellationToken cancellationToken)
    {
        if (key is null || effort.CertificateStore is not { } store)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return CachedProof.Decode(store.Read(key)) is { } cached
            && Judge(obligation, cached.Certificate, effort.StepBudget) is { Proved: true } accepted
            ? (accepted, cached.Work)
            : null;
    }

    private static void Remember(ProofEffort effort, CacheKey? key, ObligationResult result, long work, Dictionary<CacheKey, CachedProof>? pending)
    {
        if (key is null || effort.CertificateStore is not { } store || result is not { Proved: true, Certificate: { } certificate })
        {
            return;
        }

        var proof = new CachedProof(certificate, work);
        if (pending is null)
        {
            store.Write(key, proof.Encode());
        }
        else
        {
            pending[key] = proof;
        }
    }

    private static (ObligationResult Result, long Work) ProveFresh(Obligation obligation, ProofEffort effort, CoreProgram? program, CancellationToken cancellationToken,
        Dictionary<CacheKey, CachedProof>? pending = null)
    {
        int stepBudget = effort.StepBudget;
        SolverAccount? solver = effort.Account;
        long earlier = 0;
        bool quickFirst = solver is not null && obligation.Inputs.Count > 0 && SolverMayRun(obligation);
        CacheKey? key = solver is null || quickFirst ? ReusableKey(obligation, effort) : null;
        if (Reuse(obligation, effort, key, cancellationToken) is { } reused)
        {
            return reused;
        }

        if (quickFirst)
        {
            ProofAttempt quick = AutoProver.Prove(obligation.Goal, obligation.Assumptions, stepBudget, effort.WorkBudget, null, effort.OrderSeed, cancellationToken);
            if (quick.Found)
            {
                ObligationResult judgedQuick = Judge(obligation, quick.Certificate!, stepBudget);
                Remember(effort, key, judgedQuick, quick.Work, pending);
                return (judgedQuick, quick.Work);
            }

            if (quick.Open.Count > 0 && Candidates.Pick(new ObligationResult(obligation, false, obligation.Limitation ?? (obligation.Gap is { } quickGap && string.Equals(quick.Reason, CannotHold, StringComparison.Ordinal) ? quickGap : quick.Reason), null), quick.Open) is { Candidate: not null } failing)
            {
                return (failing, quick.Work);
            }

            earlier = quick.Work;
        }

        if (solver is not null && program is not null && ScreenLemma(program, obligation, solver, cancellationToken) is { } refuted)
        {
            return (new ObligationResult(obligation, false, refuted, null), earlier);
        }

        ProofAttempt attempt = AutoProver.Prove(obligation.Goal, obligation.Assumptions, stepBudget, effort.WorkBudget, solver, effort.OrderSeed, cancellationToken);
        attempt = attempt with { Work = attempt.Work + earlier };
        if (!attempt.Found)
        {
            string reason = attempt.Reason.StartsWith(AutoProver.KernelRefusedStart, StringComparison.Ordinal)
                ? attempt.Reason
                : attempt.SolverReason is { } solverReason && obligation.Limitation is null or Limits.NonLinear or Limits.TwoProducts
                ? solverReason
                : obligation.Limitation ?? (obligation.Gap is { } gap && string.Equals(attempt.Reason, CannotHold, StringComparison.Ordinal) ? gap : attempt.Reason);
            var open = new ObligationResult(obligation, false, reason, null);
            if (attempt.Open.Count > 0 && obligation.Inputs.Count > 0)
            {
                open = Candidates.Pick(open, attempt.Open);
            }

            return (open, attempt.Work);
        }

        ObligationResult judged = Judge(obligation, attempt.Certificate!, stepBudget);
        if (solver is null)
        {
            Remember(effort, key, judged, attempt.Work, pending);
        }

        return (judged, attempt.Work);
    }

    private static string? ScreenLemma(CoreProgram program, Obligation obligation, SolverAccount account, CancellationToken cancellationToken)
    {
        if (obligation.ScreenInputs.Count == 0 || obligation.ScreenInputs.Count > account.Budget.MaxUnknowns
            || obligation.Helper is not { } helper || account.Spent
            || program.FindFunction(obligation.Function) is not { IsLemma: true } lemma
            || obligation.ScreenInputs.Any(static input => input.Shape is not NumberInput { Type.Kind: CoreTypeKind.IntType }))
        {
            return null;
        }

        var checks = new List<(string Helper, int? Input, bool Expected)>();
        for (int i = 0; i < obligation.ScreenInputs.Count; i++)
        {
            string? range = obligation.ScreenInputs[i].Parameter.RangeType;
            var rules = new Stack<string>();
            while (range is not null)
            {
                if (program.RangeTypes.FirstOrDefault(r => r.Name == range) is not { } declared)
                {
                    return null;
                }

                rules.Push(declared.Helper);
                range = declared.Parent;
            }

            checks.AddRange(rules.Select(rule => (rule, (int?)i, true)));
        }

        checks.AddRange(lemma.Promises.Where(static p => p.Kind == CorePromiseKind.Requires).Select(static p => (p.Helper, (int?)null, true)));
        checks.Add((helper, null, false));

        var evaluated = new List<(CoreFunction Function, int? Input, bool Expected)>();
        var pending = new Stack<CoreFunction>();
        foreach ((string name, int? input, bool expected) in checks)
        {
            if (program.FindFunction(name) is not { } function || function.ReturnType != CoreType.Bool
                || function.Parameters.Count != (input is null ? obligation.ScreenInputs.Count : 1))
            {
                return null;
            }

            evaluated.Add((function, input, expected));
            pending.Push(function);
        }

        bool interpret = checks.Any(static check => check.Input is not null);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out CoreFunction? function))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(function.Name))
            {
                continue;
            }

            if (function.IsAsync || function.IsLemma)
            {
                return null;
            }

            foreach (CoreExpression expression in CoreWalk.Expressions(function.EntryChecks.Concat(function.Body)))
            {
                if (expression is CoreForeignCall or CoreHandleCall or CoreHandleValue or CoreAwait or CoreFunctionValue or CoreInterfaceCall
                    or CorePrimitive { Operation: CoreOperation.CallValue or CoreOperation.Print })
                {
                    return null;
                }

                if (expression is CoreCall call)
                {
                    if (program.FindFunction(call.Function) is not { } target)
                    {
                        return null;
                    }

                    interpret = true;
                    pending.Push(target);
                }
            }
        }

        CoreProgram replay = program with { Functions = [.. program.Functions.Where(function => visited.Contains(function.Name))] };
        string[] names = [.. obligation.ScreenInputs.Select(static input => ((NumberInput)input.Shape).Name)];
        return QuickScreen.Find(obligation.Goal, obligation.Assumptions, names, interpret, Confirm, account, cancellationToken);

        (string? Reason, long Work) Confirm(long[] values, int remaining)
        {
            long work = 0;
            foreach ((CoreFunction function, int? input, bool expected) in evaluated)
            {
                if (work >= remaining)
                {
                    return (null, work);
                }

                CoreRunResult result = CoreInterpreter.EvaluateBooleanHelper(replay, function, input is int index ? [values[index]] : values,
                    (int)(remaining - work), cancellationToken);
                work += Math.Min(remaining - work, result.Steps);
                if (result.Outcome != CoreRunOutcome.Finished || result.Value is not bool truth || truth != expected)
                {
                    return (null, work);
                }
            }

            return (SolverReason.FalseAtSmallValues + string.Join(", ", obligation.ScreenInputs.Select((input, i) =>
                input.Parameter.Name + " = " + values[i].ToString(CultureInfo.InvariantCulture))), work);
        }
    }

    private static bool SolverMayRun(Obligation obligation) =>
        obligation.Assumptions.Prepend(obligation.Goal).SelectMany(Logic.TermsOf).Any(static t =>
            Logic.IsProduct(t) || (t.Kind is TermKind.Divide or TermKind.Remainder && !t.Args[1].IsNumber));

    public const string CheckersDisagree = "Agni's two proof checkers disagree about this proof, so it does not count. Please report it as an Agni problem";

    public static ObligationResult Judge(Obligation obligation, string certificate, int stepBudget) =>
        Judge(obligation, certificate, stepBudget, SecondChecker.Check);

    internal static ObligationResult Judge(Obligation obligation, string certificate, int stepBudget,
        Func<string, IReadOnlyList<string>, string, int, SecondResult> secondCheck)
    {
        ArgumentNullException.ThrowIfNull(obligation);
        ArgumentNullException.ThrowIfNull(certificate);
        string[] assumptions = [.. obligation.Assumptions.Select(static a => a.Text)];
        KernelResult first = ProofKernel.Check(obligation.Goal.Text, assumptions, certificate, stepBudget);
        if (!first.IsAccepted)
        {
            return new ObligationResult(obligation, false, AutoProver.KernelRefused(first), certificate);
        }

        SecondResult second = secondCheck(obligation.Goal.Text, assumptions, certificate, stepBudget);
        return second.Accepted
            ? new ObligationResult(obligation, true, ProvedReason, certificate)
            : new ObligationResult(obligation, false,
                string.Create(CultureInfo.InvariantCulture, $"{CheckersDisagree} (second checker, step {second.Step}: {second.Reason})"), certificate);
    }

    private static List<PromiseVerdict> Promises(CoreProgram program, IReadOnlyList<FunctionSummary> functions, IReadOnlyList<FunctionSummary> tests, List<ObligationResult> results, List<LoopVerdict> loops, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var verdicts = new List<PromiseVerdict>();
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        var facts = new ProgramFacts(program, cancellationToken);
        var crowded = functions.Where(static f => f.TooComplex is not null).Select(static f => f.Name).ToList();
        var walkedTests = tests.Where(static t => t.TooComplex is null).Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
        var crowdedTests = tests.Where(static t => t.TooComplex is not null).Select(static t => t.Name).ToList();
        HashSet<string> uncheckedCallees = UncheckedCallees(program, summaries, walkedTests, cancellationToken);
        Dictionary<string, string> missingChecks = MissingPromiseChecks(program, summaries, walkedTests, results, cancellationToken);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!summaries.TryGetValue(function.Name, out FunctionSummary? summary) || !IsNamedOrLifted(function.Name, only))
            {
                continue;
            }

            if (TwinPromises.SimpleOf(program, function) is { } simple)
            {
                verdicts.Add(TwinVerdict(program, facts, function, simple, summaries, results, loops));
            }

            bool notVisited = uncheckedCallees.Contains(function.Name);
            foreach (CorePromise promise in function.Promises.Concat(function.InheritedPromises))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (function.Library is not null && (promise.Kind == CorePromiseKind.Ensures
                    || (!notVisited && !missingChecks.ContainsKey(promise.Helper) && !results.Any(r => r.Obligation.Helper == promise.Helper)
                        && !crowded.Any(c => facts.Calls(c, function.Name))
                        && !crowdedTests.Any(t => TestCalls(program, t, function.Name)))))
                {
                    continue;
                }

                PromiseVerdict verdict = promise.Kind == CorePromiseKind.Ensures
                    ? Ensures(program, function, promise, summary, results)
                    : Requires(program, function.Name, promise, results, crowded.Any(c => facts.Calls(c, function.Name)) || crowdedTests.Any(t => TestCalls(program, t, function.Name)),
                        notVisited || (function.InheritedPromises.Contains(promise) && UncheckedInterfaceCaller(program, summaries, walkedTests, promise.Helper, cancellationToken)),
                        crowded.Any(c => facts.Calls(c, function.Name) && summaries[c].TooComplex is Limits.DatabaseNotFollowed) ? Limits.DatabaseNotFollowed : Limits.TooManyPaths);
                if ((verdict.Proved || verdict.NoCaller || string.Equals(verdict.Reason, Limits.UncheckedCaller, StringComparison.Ordinal)) && missingChecks.TryGetValue(promise.Helper, out string? missed))
                {
                    verdict = new PromiseVerdict(function.Name, promise, false, missed) { HasUntriedCall = !missed.EndsWith(LoopVerdicts.NotReached, StringComparison.Ordinal) };
                }

                bool callsValue = string.Equals(verdict.Reason, Limits.MayNotFinishValue, StringComparison.Ordinal);
                if ((verdict.Proved || callsValue) && promise.Kind == CorePromiseKind.Ensures
                    && facts.MayNotFinish(function.Name, f => Finishes(program, facts, summaries, f, results)) is { } endless)
                {
                    string callee = facts.DescribeCall(function.Name, endless);
                    string calleeReason = facts.Find(endless)?.Library is not null
                        ? "the package function " + callee + " has no verified guarantee that it finishes"
                        : Limits.CalleeMayNotFinish + " (" + callee + ")";
                    verdict = verdict with { Proved = false, Reason = callsValue ? verdict.Reason + "; also " + calleeReason : calleeReason };
                }
                else if (verdict.Proved && promise.Kind == CorePromiseKind.Requires && notVisited)
                {
                    ObligationResult? unaidedCall = results.FirstOrDefault(r => r.Obligation.Kind == ObligationKind.Requires
                        && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)
                        && r.UnaidedReason is not null);
                    verdict = unaidedCall is not null
                        ? verdict with { Proved = false, Reason = "the call on " + Where(program, unaidedCall.Obligation.Span) + " in " + program.ShownName(unaidedCall.Obligation.Function) + ": " + unaidedCall.UnaidedReason }
                        : verdict with { Proved = false, Reason = Limits.UncheckedCaller };
                }

                verdicts.Add(verdict.Proved ? LoopVerdicts.Relying(program, verdict, promise.Kind == CorePromiseKind.Ensures, results, loops) : verdict);
            }
        }

        foreach (var ((iface, member), contract) in program.InterfaceContracts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (program.InterfaceImplementations.Keys.Any(key => key.Interface == iface && key.Member == member)
                || !IsNamedOrLifted(iface + "." + member, only))
            {
                continue;
            }

            bool packaged = program.LibraryInterfaceMembers.ContainsKey((iface, member));
            foreach (CorePromise promise in contract.Where(static p => p.Kind == CorePromiseKind.Requires))
            {
                PromiseVerdict verdict = Requires(program, iface + "." + member, promise, results, crowdedCaller: false,
                    UncheckedInterfaceCaller(program, summaries, walkedTests, promise.Helper, cancellationToken));
                if ((verdict.Proved || verdict.NoCaller || string.Equals(verdict.Reason, Limits.UncheckedCaller, StringComparison.Ordinal)) && missingChecks.TryGetValue(promise.Helper, out string? missed))
                {
                    verdict = new PromiseVerdict(iface + "." + member, promise, false, missed) { HasUntriedCall = !missed.EndsWith(LoopVerdicts.NotReached, StringComparison.Ordinal) };
                }

                if (!packaged || !verdict.NoCaller)
                {
                    verdicts.Add(verdict);
                }
            }
        }

        return verdicts;
    }

    internal static bool Finishes(CoreProgram program, ProgramFacts facts, Dictionary<string, FunctionSummary> walked, CoreFunction callee, List<ObligationResult> results)
    {
        if (callee.Library is { } imported)
        {
            return imported.ProvedEnsures.Count > 0;
        }

        if (Termination.Open(callee, facts) is not null)
        {
            return false;
        }

        if (walked.TryGetValue(callee.Name, out FunctionSummary? summary))
        {
            return summary.TooComplex is null && LoopVerdicts.Unfinished(program, callee.Name, results) is null;
        }

        return !CoreWalk.Statements(callee.Body).Any(static s => s is CoreLoop { Quantifier: null })
            && (!facts.CallsItself(callee.Name) || (facts.TaskOwner(callee.Name) is { } owner && Finishes(program, facts, walked, owner, results)));
    }

    private static bool TestCalls(CoreProgram program, string test, string name) =>
        program.FindTest(test) is { } found
        && CoreWalk.Expressions(found.Body).Any(e => e is CoreCall call && string.Equals(call.Function, name, StringComparison.Ordinal));

    private static bool UncheckedInterfaceCaller(CoreProgram program, Dictionary<string, FunctionSummary> walked,
        HashSet<string> walkedTests, string helper, CancellationToken cancellationToken)
    {
        return program.Functions.Concat(program.Tests).Any(caller =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (caller.Kind == CoreFunctionKind.Test ? !walkedTests.Contains(caller.Name)
                : !walked.TryGetValue(caller.Name, out var summary) || summary.TooComplex is not null)
            && CoreWalk.Statements(caller.Body).OfType<CoreCheck>().Any(check =>
                check.Kind == CoreCheckKind.Requires && check.Condition is CoreCall call && call.Function == helper);
        });
    }

    private static HashSet<string> UncheckedCallees(CoreProgram program, Dictionary<string, FunctionSummary> walked, HashSet<string> walkedTests, CancellationToken cancellationToken)
    {
        var callees = new HashSet<string>(StringComparer.Ordinal);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction caller in program.Functions.Concat(program.Tests))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool visited = caller.Kind == CoreFunctionKind.Function
                ? walked.ContainsKey(caller.Name) || (tasks.OwnerOf(caller.Name) is { } owner && walked.ContainsKey(owner))
                : walkedTests.Contains(caller.Name);
            foreach (CoreExpression expression in CoreWalk.Expressions(caller.Body))
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (expression)
                {
                    case CoreFunctionValue value:
                        callees.Add(value.Function);
                        break;
                    case CoreCall call when !visited:
                        callees.Add(call.Function);
                        break;
                }
            }
        }

        return callees;
    }

    private static PromiseVerdict Ensures(CoreProgram program, CoreFunction function, CorePromise promise, FunctionSummary summary, List<ObligationResult> results, ObligationKind kind = ObligationKind.Ensures)
    {
        if (summary.TooComplex is { } crowded)
        {
            return new PromiseVerdict(function.Name, promise, false, crowded);
        }

        var mine = results.Where(r => r.Obligation.Kind == kind
            && string.Equals(r.Obligation.Function, function.Name, StringComparison.Ordinal)
            && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)).ToList();
        if (mine.Count == 0)
        {
            return new PromiseVerdict(function.Name, promise, false, Limits.NoReturn);
        }

        if (mine.FirstOrDefault(static r => r.Counterexample is not null) is { } broken)
        {
            return new PromiseVerdict(function.Name, promise, false, "at the return on " + Where(program, broken.Obligation.Check?.Condition.Span ?? broken.Obligation.Span) + " it fails " + (broken.Counterexample!.FixedCall ? "when " + broken.Counterexample.CalledText + " is run" : "when run with " + broken.Counterexample.Shown))
            {
                Counterexample = broken.Counterexample,
            };
        }

        if ((mine.FirstOrDefault(static r => !r.Proved && !r.ReliesOnUnproved) ?? mine.FirstOrDefault(static r => !r.Proved)) is { } failed)
        {
            return new PromiseVerdict(function.Name, promise, false, failed.ReliesOnUnproved ? failed.Reason : AtReturn(program, function, failed.Obligation.Check?.Condition.Span ?? failed.Obligation.Span) + ": " + failed.Reason) { SearchInputCount = failed.SearchInputCount };
        }

        if (summary.MayNotFinish is { } open)
        {
            return new PromiseVerdict(function.Name, promise, false, open);
        }

        return LoopVerdicts.Unfinished(program, function.Name, results) is { } unfinished
            ? new PromiseVerdict(function.Name, promise, false, unfinished.Reason) { SearchInputCount = unfinished.SearchInputCount }
            : new PromiseVerdict(function.Name, promise, true, ProvedReason);
    }

    private static PromiseVerdict Requires(CoreProgram program, string function, CorePromise promise, List<ObligationResult> results, bool crowdedCaller, bool notVisited, string crowdedReason = Limits.TooManyPaths)
    {
        if (crowdedCaller)
        {
            return new PromiseVerdict(function, promise, false, crowdedReason);
        }

        var calls = results.Where(r => r.Obligation.Kind == ObligationKind.Requires
            && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)).ToList();
        if (calls.Count == 0)
        {
            return notVisited
                ? new PromiseVerdict(function, promise, false, Limits.UncheckedCaller)
                : new PromiseVerdict(function, promise, false, Limits.NoCaller) { NoCaller = true };
        }

        if (calls.FirstOrDefault(static r => r.Counterexample is not null) is { } broken)
        {
            return new PromiseVerdict(function, promise, false, "the call on " + Where(program, broken.Obligation.Span) + " in " + program.ShownName(broken.Obligation.Function) + " fails " + (broken.Counterexample!.Test is not null ? "when the test is run" : broken.Counterexample.FixedCall ? "when " + broken.Counterexample.CalledText + " is run" : "when run with " + broken.Counterexample.Shown))
            {
                Counterexample = broken.Counterexample,
            };
        }

        return (calls.FirstOrDefault(static r => !r.Proved && !r.ReliesOnUnproved) ?? calls.FirstOrDefault(static r => !r.Proved)) is { } failed
            ? new PromiseVerdict(function, promise, false, failed.ReliesOnUnproved ? failed.Reason : "the call on " + Where(program, failed.Obligation.Span) + " in " + program.ShownName(failed.Obligation.Function) + ": " + failed.Reason) { SearchInputCount = failed.SearchInputCount }
            : new PromiseVerdict(function, promise, true, ProvedReason);
    }

    private static List<OverflowVerdict> Overflows(CoreProgram program, IEnumerable<FunctionSummary> functions, List<ObligationResult> results, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var verdicts = new List<OverflowVerdict>();
        var index = new Dictionary<CorePrimitive, int>(ReferenceEqualityComparer.Instance);
        foreach (ObligationResult result in results)
        {
            if (result.Obligation.Operation is not { Span.Length: > 0, IsLoopIncrement: false } operation
                || !IsNamedOrLifted(result.Obligation.Function, only))
            {
                continue;
            }

            if (!index.TryGetValue(operation, out int at))
            {
                index.Add(operation, verdicts.Count);
                verdicts.Add(Overflow(result));
            }
            else if (!verdicts[at].IsBroken && (result.Counterexample is not null || (verdicts[at].Proved && !result.Proved)))
            {
                verdicts[at] = Overflow(result);
            }
        }

        AddMissingOperations(program, functions, verdicts, results, only, cancellationToken);
        return verdicts;
    }

    private static OverflowVerdict Overflow(ObligationResult result) =>
        result.Counterexample is { } broken
            ? new OverflowVerdict(result.Obligation.Function, result.Obligation.Operation!, false, (result.Obligation.Kind switch { ObligationKind.DivisorNotZero => "it divides by zero ", ObligationKind.ShiftCount => "its shift count is outside 0 to 63 ", ObligationKind.TextInRange when result.Obligation.Operation is { Operation: CoreOperation.TextSplit or CoreOperation.TextReplace } => "its text to look for is empty ", ObligationKind.TextInRange => "its text index is out of range ", ObligationKind.ListInRange => "its list index is out of range ", _ => "it overflows " }) + (broken.FixedCall ? "when " + broken.CalledText + " is run" : "when run with " + broken.Shown)) { Counterexample = broken }
            : new OverflowVerdict(result.Obligation.Function, result.Obligation.Operation!, result.Proved, result.Reason) { SearchInputCount = result.SearchInputCount };

    private static string AtReturn(CoreProgram program, CoreFunction function, TextSpan span) =>
        function.IsLemma && span.Length <= 1 && span.Start + span.Length == function.Span.Start + function.Span.Length
            && CoreWalk.Statements(function.Body).OfType<CoreJump>().All(j => j.Kind != CoreJumpKind.Return || j.Span == span)
            ? "at the end of the lemma " + program.ShownName(function.Name) + " on " + Where(program, function.NameSpan)
            : "at the return on " + Where(program, span);

    public static string Where(CoreProgram program, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(program);
        LinePosition position = program.PositionAt(span.Start, span);
        SourceFile source = program.SourceAt(span);
        string file = program.Modules is null ? string.Empty
            : (source.TypedPath ?? ShownPaths.FromEntry(program.Source.Path, source.Path)) + ", ";
        return file + "line " + position.Line.ToString(CultureInfo.InvariantCulture) + ", column " + position.Column.ToString(CultureInfo.InvariantCulture);
    }

    public static bool IsCompletelyProved(CoreProgram program, CoreFunction root, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(report);
        var summaries = report.Functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<CoreFunction>();
        pending.Push(root);
        while (pending.TryPop(out CoreFunction? current))
        {
            if (!seen.Add(current.Name))
            {
                continue;
            }

            if (current.IsAsync)
            {
                return false;
            }

            if (current.Library is { } imported)
            {
                if (!current.Promises.Where(static p => p.Kind == CorePromiseKind.Ensures).All(p => imported.ProvedEnsures.Contains(p.Text)))
                {
                    return false;
                }

                continue;
            }

            foreach (CoreExpression expression in CoreWalk.Expressions(current.Body))
            {
                if (expression is CoreForeignCall or CoreHandleCall or CoreHandleValue or CoreFunctionValue or CoreInterfaceCall or CoreAwait
                    or CorePrimitive { Operation: CoreOperation.CallValue })
                {
                    return false;
                }

                if (expression is CoreCall call)
                {
                    if (program.FindFunction(call.Function) is not { } callee)
                    {
                        return false;
                    }

                    pending.Push(callee);
                }
            }

            foreach (CorePromise promise in current.Promises.Concat(current.InheritedPromises))
            {
                if (program.FindFunction(promise.Helper) is { } helper)
                {
                    pending.Push(helper);
                }
            }

            if (CoreWalk.IsPromiseHelper(current.Name) || CoreDataNames.IsHelper(current.Name))
            {
                continue;
            }

            if (!summaries.TryGetValue(current.Name, out FunctionSummary? summary)
                || summary.MayNotFinish is not null || summary.TooComplex is not null)
            {
                return false;
            }

            if (report.Loops.Any(l => string.Equals(l.Function, current.Name, StringComparison.Ordinal) && (!l.Proved || l.IsBroken))
                || report.Promises.Any(p => string.Equals(p.Function, current.Name, StringComparison.Ordinal)
                    && p.Promise.Kind == CorePromiseKind.Ensures && (!p.Proved || p.IsBroken || p.IsBounded))
                || report.Overflows.Any(o => string.Equals(o.Function, current.Name, StringComparison.Ordinal) && (!o.Proved || o.IsBroken || o.IsBounded))
                || report.Asserts.Any(a => string.Equals(a.Function, current.Name, StringComparison.Ordinal) && (!a.Proved || a.IsBroken || a.IsBounded))
                || report.Keepers.Any(k => string.Equals(k.Function, current.Name, StringComparison.Ordinal) && (!k.Proved || k.IsBroken || k.IsBounded))
                || report.Unwraps.Concat(report.ExitCodes).Any(u => string.Equals(u.Function, current.Name, StringComparison.Ordinal) && (!u.Proved || u.IsBroken || u.IsBounded))
                || report.RangeFits.Any(r => string.Equals(r.Function, current.Name, StringComparison.Ordinal) && (!r.Proved || r.IsBroken || r.IsBounded))
                || report.Results.Any(r => r.Obligation.Test is null && string.Equals(r.Obligation.Function, current.Name, StringComparison.Ordinal)
                    && (!r.Proved || r.Counterexample is not null)))
            {
                return false;
            }
        }

        return true;
    }
}
