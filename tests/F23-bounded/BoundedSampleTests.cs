using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Bounded.BoundedKit;

namespace Agni.Tests.Bounded;

internal static class BoundedSampleTests
{
    private const string Repeat =
        "fn repeat(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 1 and a > 0 and n >= 0\n    ensures result == n\n{\n    var t = 0\n    var i = 0\n    while i < n {\n        t = t + a\n        i += 1\n    }\n    return t\n}\n";
    [Test(Smoke = true)]
    private static async Task A_loop_that_cannot_be_proved_is_Bounded_with_its_bound(CancellationToken cancellationToken)
    {
        WorkflowRows.CheckBounds(cancellationToken);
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

        const string RecursiveAssert =
            "fn sum_assert(n: Int) -> Int\n    requires n >= 0\n{\n    if n == 0 {\n        return 0\n    }\n    let rest = sum_assert(n - 1)\n    assert rest >= 0\n    return n + rest\n}\n";
        VerificationReport assertReport = await VerifyAsync(RecursiveAssert, 5, cancellationToken).ConfigureAwait(false);
        AssertVerdict assertVerdict = AssertIsBounded(assertReport, "sum_assert", "rest >= 0", 5);
        Check.Contains("recursive calls nest at most 5 deep", assertVerdict.Reason);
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
            ("bounded reason drops the plain search count", static async rowToken =>
            {
                string source = await SampleAsync("countdown", rowToken).ConfigureAwait(false);
                var program = CoreKit.Lower(source, FileName);
                VerificationReport plain = Verifier.Verify(program, rowToken);
                PromiseVerdict original = ProvedKit.Promise(plain, "count_down", "ensures result == 0");
                PromiseVerdict searched = original with
                {
                    Reason = original.Reason + "; a search also ran count_down with (n = 0) and did not confirm a break",
                    SearchInputCount = 1,
                };
                plain = plain with { Promises = [.. plain.Promises.Select(p => ReferenceEquals(p, original) ? searched : p)] };

                BoundedRun bounded = BoundedVerifier.Verify(program, 4, rowToken);
                PromiseVerdict verdict = IsBounded(BoundedVerifier.Merge(program, plain, bounded), "count_down", "ensures result == 0", 4);
                Check.True(!verdict.Reason.Contains("a search also ran", StringComparison.Ordinal), "the bounded reason replaces the plain reason");
                Check.True(verdict.SearchInputCount is null, "the plain count is absent with the plain note");
            }),
            ("unqualified proof wins", static async rowToken =>
            {
                const string Source = "fn fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1000\n    ensures result > amount\n{\n    assert amount + 25 > amount\n    return amount + 25\n}\n";
                VerificationReport report = await VerifyAsync(Source, 8, rowToken).ConfigureAwait(false);
                ProvedKit.IsProved(report, "fee", "ensures result > amount");
                Check.True(ProvedKit.Promise(report, "fee", "ensures result > amount").Bound is null, "a Proved promise states no bound");
                AssertIsProved(report, "fee", "amount + 25 > amount");
            }),
            ("product of unknowns in requires", static async rowToken =>
            {
                VerificationReport bounded = await VerifyAsync(Repeat, 2, rowToken).ConfigureAwait(false);
                IsBounded(bounded, "repeat", "ensures result == n", 2);
                OverflowVerdict addA = ProvedKit.Overflows(bounded, "repeat")
                    .Single(static o => o.Operation.Operation == Core.CoreOperation.AddInt && !o.Proved);
                Check.True(addA.IsBounded && addA.Bound == 2, "t + a is Bounded once a == 1 is deduced: " + addA.Reason);
                Check.True(bounded.SolverWork > 0 && bounded.SolverWork <= SolverBudget.Default.FileWork, "solver work is counted in units within the file budget: " + bounded.SolverWork);

                const string Capped =
                    "fn repeat_capped(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 1 and a > 0 and n >= 0 and n <= 2\n    ensures result == n\n{\n    var t = 0\n    var left = n\n    while left > 0 {\n        t = t + a\n        left = left - a\n    }\n    assert t == n\n    return t\n}\n";
                VerificationReport proved = await VerifyAsync(Capped, 2, rowToken).ConfigureAwait(false);
                ProvedKit.IsProved(proved, "repeat_capped", "ensures result == n");
                AssertIsProved(proved, "repeat_capped", "t == n");
                ProvedKit.AllOverflowsProved(proved, "repeat_capped");
            }),
            ("algebra solver and remainder splits in bounded loop", static async rowToken =>
            {
                const string Source =
                    "fn arch_sum(x: Int, n: Int) -> Int\n    requires x >= -100 and x <= 100 and n >= 0 and n <= 1000\n    ensures result <= 25 * n\n{\n    var total = 0\n    var i = 0\n    while i < n {\n        total = total + x * (10 - x)\n        assert (i * i * i - i) % 3 == 0\n        i += 1\n    }\n    return total\n}\n";
                VerificationReport report = await VerifyAsync(Source, 1, rowToken).ConfigureAwait(false);
                IsBounded(report, "arch_sum", "ensures result <= 25 * n", 1);
                AssertIsProved(report, "arch_sum", "(i * i * i - i) % 3 == 0");
            }),
            ("assert in bounded loop and completed loop", static async rowToken =>
            {
                const string Source =
                    "fn walk_sum(n: Int) -> Int\n    requires n >= 0 and n <= 5\n{\n    var left = n\n    var taken = 0\n    while left > 0 {\n        left = left - 1\n        taken = taken + 1\n        assert left + taken == n\n    }\n    return taken\n}\n";
                VerificationReport plain = await PlainAsync(Source, rowToken).ConfigureAwait(false);
                AssertNotBounded(plain, "walk_sum", "left + taken == n");
                AssertVerdict bounded = AssertIsBounded(await VerifyAsync(Source, 4, rowToken).ConfigureAwait(false), "walk_sum", "left + taken == n", 4);
                Check.Contains("no input breaks it while each loop runs at most 4 times", bounded.Reason);
                AssertIsProved(await VerifyAsync(Source, 5, rowToken).ConfigureAwait(false), "walk_sum", "left + taken == n");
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
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("fixed three-round loop at bound 2", static async rowToken =>
            {
                string source = await SampleAsync("plus-three", rowToken).ConfigureAwait(false);
                VerificationReport report = await VerifyAsync(source, 2, rowToken).ConfigureAwait(false);
                NotBounded(report, "plus_three", "ensures result == x + 3");
                Check.Contains("reached it with no input at all, so the bound says nothing about it", ProvedKit.Promise(report, "plus_three", "ensures result == x + 3").Reason);
                Check.Equal(1, ProvedKit.Overflows(report, "plus_three").Count(static o => o.IsBounded && o.Bound == 2), "t + 1 runs in the first 2 rounds and is Bounded");
            }),
            ("assert after unreached loop exit", static async rowToken =>
            {
                const string Source =
                    "fn late_assert(n: Int) -> Int\n    requires n >= 0\n{\n    var i = 0\n    while i < n {\n        i = i + 2\n    }\n    if i >= 6 {\n        assert i % 2 == 0\n    }\n    return i\n}\n";
                VerificationReport report = await VerifyAsync(Source, 2, rowToken).ConfigureAwait(false);
                AssertNotBounded(report, "late_assert", "i % 2 == 0");
                Check.Contains("reached it with no input at all, so the bound says nothing about it", AssertOf(report, "late_assert", "i % 2 == 0").Reason);
            }),
            ("nonlinear step loop unreached within bound", static async rowToken =>
            {
                const string Source =
                    "fn step_three(a: Int, b: Int, x: Int) -> Int\n    requires a * b == 1 and a > 0 and x >= 0 and x <= 100\n    ensures result == x + 3\n{\n    var t = x\n    var i = 0\n    while i < 3 {\n        t = t + 1\n        i = i + a\n    }\n    assert t == x + 3\n    return t\n}\n";
                VerificationReport report = await VerifyAsync(Source, 2, rowToken).ConfigureAwait(false);
                NotBounded(report, "step_three", "ensures result == x + 3");
                AssertNotBounded(report, "step_three", "t == x + 3");
                Check.Contains("reached it with no input at all, so the bound says nothing about it", ProvedKit.Promise(report, "step_three", "ensures result == x + 3").Reason);
                Check.Contains("reached it with no input at all, so the bound says nothing about it", AssertOf(report, "step_three", "t == x + 3").Reason);
                VerificationReport larger = await VerifyAsync(Source, 4, rowToken).ConfigureAwait(false);
                ProvedKit.IsProved(larger, "step_three", "ensures result == x + 3");
                AssertIsProved(larger, "step_three", "t == x + 3");
            }),
        ];
        foreach (var row in rows)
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

    [Test(TimeoutSeconds = 180)]
    private static async Task A_path_within_the_bound_that_cannot_be_proved_is_never_Bounded(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("repeat is Bounded with the solver and stays not sure when solver budget is 0", static async rowToken =>
            {
                IsBounded(await VerifyAsync(Repeat, 2, rowToken).ConfigureAwait(false), "repeat", "ensures result == n", 2);
                Core.CoreProgram program = CoreKit.Lower(Repeat, FileName);
                VerificationReport withoutBudget = await BoundedChecks.VerifyAsync(
                    program, 2, runMain: true, SolverBudget.Default with { FileWork = 0 }, rowToken).ConfigureAwait(false);
                NotBounded(withoutBudget, "repeat", "ensures result == n");
            }),
            ("shared per-file solver budget spent in plain pass leaves none for bounded pass", static async rowToken =>
            {
                const string WithPlainLemma =
                    "lemma motzkin(x: Int, y: Int)\n    ensures x * x * x * x * y * y + x * x * y * y * y * y + 1 >= 3 * x * x * y * y\n{ }\n\n"
                    + Repeat;
                Core.CoreProgram program = CoreKit.Lower(WithPlainLemma, FileName);
                VerificationReport plain = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, rowToken).ConfigureAwait(false);
                Check.True(plain.SolverWork > 0, "the plain pass spent solver units on motzkin");
                SolverBudget cappedToPlain = SolverBudget.Default with { FileWork = plain.SolverWork };
                BoundedRun? bounded = await BoundedChecks.RunAsync(program, plain, 2, runMain: true, new ReplayRuns(), null, cappedToPlain, rowToken).ConfigureAwait(false);
                VerificationReport merged = BoundedVerifier.Merge(program, plain, bounded!);
                NotBounded(merged, "repeat", "ensures result == n");
                Check.Equal(plain.SolverWork, merged.SolverWork, "total solver work stays within the shared per-file budget");
            }),
            ("unprovable polynomial path stays not sure for both promise and assert", static async rowToken =>
            {
                const string MotzkinLoop =
                    "fn motzkin_sum(x: Int, y: Int, n: Int) -> Int\n    requires n >= 0\n    ensures result >= 0\n{\n    var t = 0\n    var i = 0\n    while i < n {\n        let term = x * x * x * x * y * y + x * x * y * y * y * y + 1 - 3 * x * x * y * y\n        t = t + term\n        i += 1\n    }\n    return t\n}\n\n"
                    + "fn motzkin_check(x: Int, y: Int, n: Int) -> Int\n    requires n >= 0\n{\n    var i = 0\n    while i < n {\n        let term = x * x * x * x * y * y + x * x * y * y * y * y + 1 - 3 * x * x * y * y\n        assert term >= 0\n        i += 1\n    }\n    return i\n}\n";
                VerificationReport report = await VerifyAsync(MotzkinLoop, 2, rowToken).ConfigureAwait(false);
                NotBounded(report, "motzkin_sum", "ensures result >= 0");
                AssertNotBounded(report, "motzkin_check", "term >= 0");
            }),
        ];
        foreach (var row in rows)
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
    private static async Task Too_many_paths_within_the_bound_stays_not_sure(CancellationToken cancellationToken)
    {
        const string Source = "fn grid(a: Int, b: Int, c: Int) -> Int\n    requires a >= 0 and b >= 0 and c >= 0\n    ensures result >= 0\n{\n    var cells = 0\n    for i in 0..a {\n        for j in 0..b {\n            for k in 0..c {\n                cells = 1\n            }\n        }\n    }\n    assert cells <= 1\n    return cells\n}\n";
        VerificationReport report = await VerifyAsync(Source, 40, cancellationToken).ConfigureAwait(false);
        NotBounded(report, "grid", "ensures result >= 0");
        AssertNotBounded(report, "grid", "cells <= 1");
        Check.Contains("; with --bounded 40: " + Limits.TooManyPaths, ProvedKit.Promise(report, "grid", "ensures result >= 0").Reason);
        Check.Contains("; with --bounded 40: " + Limits.TooManyPaths, AssertOf(report, "grid", "cells <= 1").Reason);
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

        BoundedRun solved = BoundedVerifier.Verify(CoreKit.Lower(Repeat, FileName), 2, SolverBudget.Default, null, cancellationToken);
        EveryBoundedProofPassesTheKernel(solved);
    }
}
