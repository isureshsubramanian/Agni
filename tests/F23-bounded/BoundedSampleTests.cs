using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Bounded.BoundedKit;

namespace Agni.Tests.Bounded;

internal static class BoundedSampleTests
{
    [Test(Smoke = true)]
    private static async Task A_loop_that_cannot_be_proved_is_Bounded_with_its_bound(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("countdown", cancellationToken).ConfigureAwait(false);
        VerificationReport plain = await PlainAsync(source, cancellationToken).ConfigureAwait(false);
        ProvedKit.NotSure(plain, "count_down", "ensures result == 0", "decreases");
        (int Bound, string Reason)[] rows =
        [
            (8, "no input breaks it while each loop runs at most 8 times"),
            (1, "at most 1 times"),
            (3, "at most 3 times"),
            (12, "at most 12 times"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                PromiseVerdict verdict = IsBounded(await VerifyAsync(source, row.Bound, cancellationToken).ConfigureAwait(false), "count_down", "ensures result == 0", row.Bound);
                Check.Contains(row.Reason, verdict.Reason);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"bound {row.Bound}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Recursion_is_Bounded_by_how_deep_the_calls_nest(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("sum", cancellationToken).ConfigureAwait(false);
        VerificationReport report = await VerifyAsync(source, 5, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBounded(report, "sum_down", "ensures result >= n", 5);
        Check.Contains("recursive calls nest at most 5 deep", verdict.Reason);
        OverflowVerdict plus = ProvedKit.Overflows(report, "sum_down").Single(o => o.Operation.Operation == Core.CoreOperation.AddInt);
        Check.True(plus.IsBounded && plus.Bound == 5, "n + sum_down(n - 1) cannot overflow within the bound: " + plus.Reason);
    }

    [Test]
    private static async Task An_overflow_check_inside_a_loop_is_Bounded(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("steps", cancellationToken).ConfigureAwait(false);
        VerificationReport report = await VerifyAsync(source, 8, cancellationToken).ConfigureAwait(false);
        IsBounded(report, "steps", "ensures result == n", 8);
        IReadOnlyList<OverflowVerdict> overflows = ProvedKit.Overflows(report, "steps");
        Check.Equal(1, overflows.Count(static o => o.IsBounded && o.Bound == 8), "done + 1 is Bounded");
        Check.Equal(1, overflows.Count(static o => o.Proved), "left - 1 is Proved, because left > 0 inside the loop");
    }

    [Test(Smoke = true)]
    private static async Task Bounded_verification_keeps_or_establishes_unqualified_proofs(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("fixed loop count", static async rowToken =>
            {
                string source = await SampleAsync("plus-three", rowToken).ConfigureAwait(false);
                VerificationReport plain = await PlainAsync(source, rowToken).ConfigureAwait(false);
                Check.True(!ProvedKit.Promise(plain, "plus_three", "ensures result == x + 3").Proved, "without --bounded the loop is not followed");
                VerificationReport report = await VerifyAsync(source, 3, rowToken).ConfigureAwait(false);
                ProvedKit.IsProved(report, "plus_three", "ensures result == x + 3");
                ProvedKit.AllOverflowsProved(report, "plus_three");
            }),
            ("requires bounds the loop", static async rowToken =>
            {
                const string Source = "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 5\n    ensures result == n\n{\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return i\n}\n";
                ProvedKit.IsProved(await VerifyAsync(Source, 5, rowToken).ConfigureAwait(false), "count", "ensures result == n");
                IsBounded(await VerifyAsync(Source, 4, rowToken).ConfigureAwait(false), "count", "ensures result == n", 4);
            }),
            ("unqualified proof wins", static async rowToken =>
            {
                const string Source = "fn fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1000\n    ensures result > amount\n{\n    return amount + 25\n}\n";
                VerificationReport report = await VerifyAsync(Source, 8, rowToken).ConfigureAwait(false);
                ProvedKit.IsProved(report, "fee", "ensures result > amount");
                Check.True(ProvedKit.Promise(report, "fee", "ensures result > amount").Bound is null, "a Proved promise states no bound");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task A_bound_no_run_finishes_within_says_nothing_about_the_result(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("plus-three", cancellationToken).ConfigureAwait(false);
        VerificationReport report = await VerifyAsync(source, 2, cancellationToken).ConfigureAwait(false);
        NotBounded(report, "plus_three", "ensures result == x + 3");
        Check.Contains("reached it with no input at all, so the bound says nothing about it", ProvedKit.Promise(report, "plus_three", "ensures result == x + 3").Reason);
        Check.Equal(1, ProvedKit.Overflows(report, "plus_three").Count(static o => o.IsBounded && o.Bound == 2), "t + 1 runs in the first 2 rounds and is Bounded");
    }

    [Test]
    private static async Task A_path_within_the_bound_that_cannot_be_proved_is_never_Bounded(CancellationToken cancellationToken)
    {
        const string Source = "fn repeat(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 1 and a > 0 and n >= 0\n    ensures result == n\n{\n    var t = 0\n    var i = 0\n    while i < n {\n        t = t + a\n        i += 1\n    }\n    return t\n}\n";
        VerificationReport report = await VerifyAsync(Source, 3, cancellationToken).ConfigureAwait(false);
        NotBounded(report, "repeat", "ensures result == n");
    }

    [Test]
    private static async Task Too_many_paths_within_the_bound_stays_not_sure(CancellationToken cancellationToken)
    {
        const string Source = "fn grid(a: Int, b: Int, c: Int) -> Int\n    requires a >= 0 and b >= 0 and c >= 0\n    ensures result >= 0\n{\n    var cells = 0\n    for i in 0..a {\n        for j in 0..b {\n            for k in 0..c {\n                cells = 1\n            }\n        }\n    }\n    return cells\n}\n";
        VerificationReport report = await VerifyAsync(Source, 40, cancellationToken).ConfigureAwait(false);
        NotBounded(report, "grid", "ensures result >= 0");
        Check.Contains("; with --bounded 40: " + Limits.TooManyPaths, ProvedKit.Promise(report, "grid", "ensures result >= 0").Reason);
        Core.CoreProgram program = CoreKit.Lower(Source, FileName);
        BoundedRun run = await Agni.Diagnostics.DeepWork.RunAsync(() => BoundedVerifier.Verify(program, 40, cancellationToken), cancellationToken).ConfigureAwait(false);
        Check.True(!run.Functions.ContainsKey("grid"), "41 x 41 x 41 paths are more than the walker follows");
        Check.Contains(Limits.TooManyPaths, run.Report.Promises.Single(static p => p.Promise.Kind == Core.CorePromiseKind.Ensures).Reason);
    }

    [Test]
    private static async Task Every_proof_behind_a_Bounded_verdict_passes_the_kernel(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string name in (string[])["countdown", "sum", "steps"])
        {
            string source = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
            BoundedRun run = BoundedVerifier.Verify(CoreKit.Lower(source, FileName), 6, cancellationToken);
            EveryBoundedProofPassesTheKernel(run);
        }
    }
}
