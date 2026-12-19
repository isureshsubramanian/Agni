using System.Globalization;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Kernel;
using Agni.Prover;

namespace Agni.Obligations;

public sealed record ObligationResult(Obligation Obligation, bool Proved, string Reason, string? Certificate);

public sealed record PromiseVerdict(string Function, CorePromise Promise, bool Proved, string Reason);

public sealed record OverflowVerdict(string Function, CorePrimitive Operation, bool Proved, string Reason);

public sealed record VerificationReport(
    IReadOnlyList<PromiseVerdict> Promises,
    IReadOnlyList<OverflowVerdict> Overflows,
    IReadOnlyList<ObligationResult> Results)
{
    public IReadOnlySet<CoreExpression> ProvedSafe
    {
        get
        {
            var safe = new HashSet<CoreExpression>(ReferenceEqualityComparer.Instance);
            foreach (OverflowVerdict overflow in Overflows)
            {
                if (overflow.Proved && overflow.Operation.Operation is CoreOperation.AddInt or CoreOperation.SubtractInt
                    or CoreOperation.MultiplyInt or CoreOperation.NegateInt)
                {
                    safe.Add(overflow.Operation);
                }
            }

            return safe;
        }
    }
}

public static class Verifier
{
    public const string ProvedReason = "proved";

    public const long FileWorkBudget = 50_000_000;

    public const string FileBudgetUsed = "the proof budget for this file was used up before this was tried";

    public static VerificationReport Verify(CoreProgram program, CancellationToken cancellationToken) =>
        Verify(program, ProofKernel.DefaultStepBudget, cancellationToken);

    public static VerificationReport Verify(CoreProgram program, int stepBudget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ObligationSet set = ObligationGenerator.Generate(program);
        var results = new List<ObligationResult>();
        var cache = new Dictionary<string, ObligationResult>(StringComparer.Ordinal);
        long work = 0;
        foreach (Obligation obligation in set.Obligations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = obligation.Goal.Text + "\n" + string.Join("\n", obligation.Assumptions.Select(static a => a.Text));
            if (!cache.TryGetValue(key, out ObligationResult? known))
            {
                if (work > FileWorkBudget)
                {
                    known = new ObligationResult(obligation, false, FileBudgetUsed, null);
                }
                else
                {
                    (known, long spent) = Attempt(obligation, stepBudget);
                    work += spent;
                }

                cache.Add(key, known);
            }

            results.Add(known with { Obligation = obligation });
        }

        return new VerificationReport(Promises(program, set, results), Overflows(results), results);
    }

    public static ObligationResult Prove(Obligation obligation, int stepBudget) => Attempt(obligation, stepBudget).Result;

    private static (ObligationResult Result, long Work) Attempt(Obligation obligation, int stepBudget)
    {
        ArgumentNullException.ThrowIfNull(obligation);
        ProofAttempt attempt = AutoProver.Prove(obligation.Goal, obligation.Assumptions, stepBudget, AutoProver.DefaultWorkBudget);
        if (!attempt.Found)
        {
            return (new ObligationResult(obligation, false, obligation.Limitation ?? attempt.Reason, null), attempt.Work);
        }

        return (Judge(obligation, attempt.Certificate!, stepBudget), attempt.Work);
    }

    public static ObligationResult Judge(Obligation obligation, string certificate, int stepBudget)
    {
        ArgumentNullException.ThrowIfNull(obligation);
        ArgumentNullException.ThrowIfNull(certificate);
        KernelResult checkedResult = ProofKernel.Check(
            obligation.Goal.Text,
            [.. obligation.Assumptions.Select(static a => a.Text)],
            certificate,
            stepBudget);
        return checkedResult.IsAccepted
            ? new ObligationResult(obligation, true, ProvedReason, certificate)
            : new ObligationResult(
                obligation,
                false,
                "the kernel refused the prover's certificate at step " + checkedResult.Step.ToString(CultureInfo.InvariantCulture) + ": " + checkedResult.Reason,
                certificate);
    }

    private static List<PromiseVerdict> Promises(CoreProgram program, ObligationSet set, List<ObligationResult> results)
    {
        var verdicts = new List<PromiseVerdict>();
        var summaries = set.Functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        var facts = new ProgramFacts(program);
        var crowded = set.Functions.Where(static f => f.TooComplex is not null).Select(static f => f.Name).ToList();
        foreach (CoreFunction function in program.Functions)
        {
            if (!summaries.TryGetValue(function.Name, out FunctionSummary? summary))
            {
                continue;
            }

            foreach (CorePromise promise in function.Promises)
            {
                verdicts.Add(promise.Kind == CorePromiseKind.Ensures
                    ? Ensures(program, function, promise, summary, results)
                    : Requires(program, function, promise, results, crowded.Any(c => facts.Calls(c, function.Name))));
            }
        }

        return verdicts;
    }

    private static PromiseVerdict Ensures(CoreProgram program, CoreFunction function, CorePromise promise, FunctionSummary summary, List<ObligationResult> results)
    {
        if (summary.TooComplex is { } crowded)
        {
            return new PromiseVerdict(function.Name, promise, false, crowded);
        }

        var mine = results.Where(r => r.Obligation.Kind == ObligationKind.Ensures
            && string.Equals(r.Obligation.Function, function.Name, StringComparison.Ordinal)
            && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)).ToList();
        if (mine.Count == 0)
        {
            return new PromiseVerdict(function.Name, promise, false, Limits.NoReturn);
        }

        if (mine.FirstOrDefault(static r => !r.Proved) is { } failed)
        {
            return new PromiseVerdict(function.Name, promise, false, "at the return on " + Where(program, failed.Obligation.Span) + ": " + failed.Reason);
        }

        return summary.MayNotFinish is { } open
            ? new PromiseVerdict(function.Name, promise, false, open)
            : new PromiseVerdict(function.Name, promise, true, ProvedReason);
    }

    private static PromiseVerdict Requires(CoreProgram program, CoreFunction function, CorePromise promise, List<ObligationResult> results, bool crowdedCaller)
    {
        if (crowdedCaller)
        {
            return new PromiseVerdict(function.Name, promise, false, Limits.TooManyPaths);
        }

        var calls = results.Where(r => r.Obligation.Kind == ObligationKind.Requires
            && string.Equals(r.Obligation.Helper, promise.Helper, StringComparison.Ordinal)).ToList();
        if (calls.Count == 0)
        {
            return new PromiseVerdict(function.Name, promise, false, Limits.NoCaller);
        }

        return calls.FirstOrDefault(static r => !r.Proved) is { } failed
            ? new PromiseVerdict(function.Name, promise, false, "the call on " + Where(program, failed.Obligation.Span) + " in " + failed.Obligation.Function + ": " + failed.Reason)
            : new PromiseVerdict(function.Name, promise, true, ProvedReason);
    }

    private static List<OverflowVerdict> Overflows(List<ObligationResult> results)
    {
        var verdicts = new List<OverflowVerdict>();
        var index = new Dictionary<CorePrimitive, int>(ReferenceEqualityComparer.Instance);
        foreach (ObligationResult result in results)
        {
            if (result.Obligation.Operation is not { } operation)
            {
                continue;
            }

            if (!index.TryGetValue(operation, out int at))
            {
                index.Add(operation, verdicts.Count);
                verdicts.Add(new OverflowVerdict(result.Obligation.Function, operation, result.Proved, result.Reason));
            }
            else if (verdicts[at].Proved && !result.Proved)
            {
                verdicts[at] = verdicts[at] with { Proved = false, Reason = result.Reason };
            }
        }

        return verdicts;
    }

    public static string Where(CoreProgram program, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(program);
        LinePosition position = program.Source.GetPosition(Math.Min(span.Start, program.Source.Text.Length));
        return "line " + position.Line.ToString(CultureInfo.InvariantCulture) + ", column " + position.Column.ToString(CultureInfo.InvariantCulture);
    }
}
