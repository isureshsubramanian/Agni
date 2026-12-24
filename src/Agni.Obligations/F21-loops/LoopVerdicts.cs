using Agni.Core;

namespace Agni.Obligations;

public enum LoopFailure
{
    None,
    Start,
    Kept,
    Shrink,
}

public sealed record LoopVerdict(string Function, CoreLoopPromise Promise, bool Proved, LoopFailure Failure, string Reason)
{
    public int? SearchInputCount { get; init; }

    public bool OthersRetried { get; init; }

    public Counterexample? Counterexample { get; init; }

    public bool IsBroken => Counterexample is not null;
}

public static class LoopVerdicts
{
    public const string NotReached = "no path of the function reaches it, so nothing about it was checked";

    public const string ThroughOthers = "it calls itself through another function, and every function in that circle needs a decreases line, so this line does not show that the function finishes";

    public const string ThroughValue = "a function value that is called on the way may come back to this function, and such a call is not checked to get smaller, so this line does not show that the function finishes; call the function by its name instead";

    public const string ThroughInterface = "it may call itself through an interface, and the prover cannot follow a circle through an interface yet, so this line does not show that the function finishes";

    public static string TestCaller(string test) => "test \"" + test + "\"";

    internal static Dictionary<string, string> Crowded(ObligationSet set)
    {
        var crowded = set.Functions.Where(static f => f.TooComplex is not null).ToDictionary(static f => f.Name, static f => f.TooComplex!, StringComparer.Ordinal);
        foreach (FunctionSummary test in set.Tests.Where(static t => t.TooComplex is not null))
        {
            crowded[TestCaller(test.Name)] = test.TooComplex!;
        }

        return crowded;
    }

    public static IEnumerable<(string Function, CoreLoopPromise Promise)> All(CoreProgram program) => All(program, CancellationToken.None);

    internal static IEnumerable<(string Function, CoreLoopPromise Promise)> All(CoreProgram program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name))
            {
                continue;
            }

            foreach (CoreLoopPromise promise in CoreWalk.LoopPromises(function.Body))
            {
                yield return (function.Name, promise);
            }

            if (function.Decreases is { } shrinking)
            {
                yield return (function.Name, shrinking);
            }
        }

        foreach (CoreFunction test in program.Tests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string caller = TestCaller(test.Name);
            foreach (CoreLoopPromise promise in CoreWalk.LoopPromises(test.Body))
            {
                yield return (caller, promise);
            }
        }
    }

    private static string? OpenCircle(CoreFunction function, ProgramFacts facts) =>
        facts.InInterfaceCircle(function.Name) ? ThroughInterface : Termination.MissesALine(function, facts)
            ? facts.ThroughHelper(function.Name) is { } helper ? "this line does not show that the function finishes: " + helper : ThroughOthers
            : facts.ComesBackThroughValue(function.Name) ? ThroughValue : null;

    internal static List<LoopVerdict> Judge(CoreProgram program, ObligationSet set, IReadOnlyList<ObligationResult> results, CancellationToken cancellationToken = default)
    {
        var walked = set.Functions.Select(static f => f.Name)
            .Concat(set.Tests.Select(static t => TestCaller(t.Name)))
            .ToHashSet(StringComparer.Ordinal);
        Dictionary<string, string> crowded = Crowded(set);
        var verdicts = new List<LoopVerdict>();
        ProgramFacts? facts = null;
        foreach ((string function, CoreLoopPromise promise) in All(program, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!walked.Contains(function))
            {
                continue;
            }

            if (crowded.TryGetValue(function, out string? reason))
            {
                verdicts.Add(new LoopVerdict(function, promise, false, LoopFailure.None, reason));
                continue;
            }

            var mine = results.Where(r => string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)).ToList();
            if (mine.All(static r => r.Proved)
                && (facts ??= new ProgramFacts(program, cancellationToken)).Find(function) is { } owner && ReferenceEquals(owner.Decreases, promise)
                && OpenCircle(owner, facts) is { } open)
            {
                verdicts.Add(new LoopVerdict(function, promise, false, LoopFailure.None, open));
                continue;
            }

            if (mine.Count == 0)
            {
                verdicts.Add(new LoopVerdict(function, promise, false, LoopFailure.None, NotReached));
                continue;
            }

            ObligationResult? failed = null;
            foreach (ObligationKind kind in (ObligationKind[])[ObligationKind.InvariantStart, ObligationKind.InvariantKept, ObligationKind.DecreasesBounded, ObligationKind.DecreasesShrinks])
            {
                failed ??= mine.FirstOrDefault(r => r.Obligation.Kind == kind && !r.Proved && !IsOwnCheck(r))
                    ?? mine.FirstOrDefault(r => r.Obligation.Kind == kind && !r.Proved);
            }

            verdicts.Add(failed is null
                ? new LoopVerdict(function, promise, true, LoopFailure.None, Verifier.ProvedReason)
                : (failed.ReliesOnUnproved || RestsOnEndlessLemma(failed) || IsArithmeticOnly(mine, failed.Obligation.Kind)
                    ? new LoopVerdict(function, promise, false, LoopFailure.None, failed.Reason)
                    : new LoopVerdict(function, promise, false, FailureOf(failed.Obligation.Kind), Describe(program, promise, failed))) with { SearchInputCount = failed.SearchInputCount });
        }

        return verdicts;
    }

    internal static (string Reason, int? SearchInputCount)? Unfinished(CoreProgram program, string function, IReadOnlyList<ObligationResult> results)
    {
        ObligationResult? open = results.FirstOrDefault(r => string.Equals(r.Obligation.Function, function, StringComparison.Ordinal)
            && Termination.IsTermination(r.Obligation.Kind) && !r.Proved);
        if (open is null)
        {
            var others = results.Where(r => Termination.IsTermination(r.Obligation.Kind) && !r.Proved
                && !string.Equals(r.Obligation.Function, function, StringComparison.Ordinal)).ToList();
            if (others.Count == 0)
            {
                return null;
            }

            var facts = new ProgramFacts(program);
            open = others.FirstOrDefault(r => facts.InCircle(function, r.Obligation.Function));
            if (open is null)
            {
                return null;
            }

            var unfinished = Unfinished(program, open.Obligation.Function, results)!.Value;
            return (Limits.Finishing + "it calls itself through " + program.ShownName(open.Obligation.Function) + ", whose "
                + unfinished.Reason[Limits.Finishing.Length..], unfinished.SearchInputCount);
        }

        CoreLoopPromise? promise = All(program).Select(static p => p.Promise)
            .FirstOrDefault(p => string.Equals(p.Helper, open.Obligation.Helper, StringComparison.Ordinal));
        string reason = promise is null || open.ReliesOnUnproved || RestsOnEndlessLemma(open) ? open.Reason : "'" + promise.Text + "' " + Describe(program, promise, open);
        return (Limits.Finishing + reason, open.SearchInputCount);
    }

    internal static PromiseVerdict Relying(CoreProgram program, PromiseVerdict verdict, bool ensures, IReadOnlyList<ObligationResult> results, IReadOnlyList<LoopVerdict> loops)
    {
        var users = new HashSet<string>(StringComparer.Ordinal);
        if (ensures)
        {
            users.Add(verdict.Function);
        }
        else
        {
            users.UnionWith(results.Where(r => r.Obligation.Kind == ObligationKind.Requires
                && string.Equals(r.Obligation.Helper, verdict.Promise.Helper, StringComparison.Ordinal)).Select(static r => r.Obligation.Function));
        }

        LoopVerdict? weak = loops.FirstOrDefault(l => l.Promise.IsInvariant && !l.Proved && !l.OthersRetried && users.Contains(l.Function));
        return weak is null
            ? verdict
            : verdict with { Proved = false, Reason = "it relies on '" + weak.Promise.Text + "' in " + program.ShownName(weak.Function) + ", which is not proved", SearchInputCount = null };
    }

    private static bool RestsOnEndlessLemma(ObligationResult result) =>
        result.Reason?.StartsWith(Limits.LemmaUses, StringComparison.Ordinal) == true;

    private static bool IsArithmeticOnly(List<ObligationResult> mine, ObligationKind kind) =>
        mine.Where(r => r.Obligation.Kind == kind && !r.Proved)
            .All(IsOwnCheck);

    private static bool IsOwnCheck(ObligationResult result) =>
        string.Equals(result.Obligation.Limitation, Limits.InvariantArithmetic, StringComparison.Ordinal)
        || string.Equals(result.Obligation.Limitation, Limits.InvariantLookup, StringComparison.Ordinal)
        || string.Equals(result.Obligation.Limitation, Limits.InvariantNoBitsLost, StringComparison.Ordinal);

    private static LoopFailure FailureOf(ObligationKind kind) => kind switch
    {
        ObligationKind.InvariantStart => LoopFailure.Start,
        ObligationKind.InvariantKept => LoopFailure.Kept,
        _ => LoopFailure.Shrink,
    };

    private static string Describe(CoreProgram program, CoreLoopPromise promise, ObligationResult failed)
    {
        bool call = failed.Obligation.Span != promise.Span;
        string at = call ? " at the call on " + Verifier.Where(program, failed.Obligation.Span) : string.Empty;
        if (failed.Obligation.Limitation is { } cause && failed.Counterexample is null
            && failed.Obligation.Kind is ObligationKind.InvariantStart or ObligationKind.InvariantKept)
        {
            string rest = failed.Reason.StartsWith(cause, StringComparison.Ordinal) ? failed.Reason[cause.Length..] : string.Empty;
            string when = failed.Obligation.Kind == ObligationKind.InvariantStart
                ? ", so it was not checked when the loop is first reached"
                : ", so it was not checked after one more time round the loop";
            return cause + when + rest;
        }

        string what = failed.Obligation.Kind switch
        {
            ObligationKind.InvariantStart => "fails at the start: it may be false when the loop is first reached",
            ObligationKind.InvariantKept => "is not kept: it may be false after one more time round the loop",
            ObligationKind.DecreasesBounded => call
                ? "does not shrink: it may be below 0" + at
                : "does not shrink: it may be below 0 while the loop goes on",
            _ => call
                ? "does not shrink: it may not get smaller" + at
                : "does not shrink: one time round the loop may not make it smaller",
        };
        return what + " (" + failed.Reason + ")";
    }
}
