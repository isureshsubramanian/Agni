using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class LemmaVerifyTests
{
    private const string SameDouble =
        "lemma same_double(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    if n > 0 {\n        same_double(n - 1)\n    }\n}\n\n";

    private const string FastDouble =
        "fn fast_double(n: Int) -> Int\n    requires n >= 0 and n <= 1_000_000\n    ensures result == slow_double(n)\n{\n    same_double(n)\n    return n * 2\n}\n";

    [Test(Smoke = true)]
    private static Task Lemma_call_proof_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("callee requires", Callers_rely_on_proved_lemmas_with_met_requires),
                ("smaller recursive arguments", Induction_requires_a_smaller_lemma_call),
            ],
            cancellationToken);

    private static async Task Callers_rely_on_proved_lemmas_with_met_requires(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("proved lemma", static async rowToken =>
            {
                VerificationReport report = Verify(await SampleAsync("fast-equals-simple", rowToken).ConfigureAwait(false), rowToken);
                IsProved(report, "same_double", "ensures slow_double(n) == n * 2");
                Check.True(Decreases(report, "same_double").Proved, "decreases n is proved");
                IsProved(report, "fast_double", "ensures result == slow_double(n)");
                Check.True(Step(report, "fast_double", "lemma call same_double(n)").Proved, "the lemma call is proved");
                Check.True(report.Overflows.Single(static o => o.Function == "fast_double").Proved, "n * 2 cannot overflow");
            }),
            ("missing lemma call", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "fn fast_double(n: Int) -> Int\n    requires n >= 0 and n <= 1_000_000\n    ensures result == slow_double(n)\n{\n    return n * 2\n}\n", rowToken);
                Check.True(!Promise(report, "fast_double", "ensures result == slow_double(n)").Proved, "it needs the lemma");
            }),
            ("unproved lemma", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "lemma wrong(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 3\n    decreases n\n{\n    if n > 0 {\n        wrong(n - 1)\n    }\n}\n\n"
                    + "fn triple(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == slow_double(n)\n{\n    wrong(n)\n    return n * 3\n}\n",
                    rowToken);
                Check.True(!Promise(report, "wrong", "ensures slow_double(n) == n * 3").Proved, "the wrong lemma is not proved");
                NotSure(report, "triple", "ensures result == slow_double(n)", "relies on the lemma call wrong(n)");
                ProofStepVerdict step = Step(report, "triple", "lemma call wrong(n)");
                Check.True(!step.Proved, "the call of a wrong lemma is not sure");
                Check.Contains("the lemma wrong is not proved itself", step.Reason);
                Check.True(report.Promises.All(static p => !p.Reason.Contains("broken", StringComparison.OrdinalIgnoreCase) || p.Proved), "a lemma is never replayed, so nothing is Broken");
            }),
            ("Int item bounds in lemmas", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "lemma fits(xs: List<Int>)\n    requires xs.length > 0\n    ensures xs[0] <= 9223372036854775807\n{ }\n", rowToken);
                Check.True(!Promise(report, "fits", "ensures xs[0] <= 9223372036854775807").Proved, "the lemma uses mathematical integers");
            }),
            ("unproved lemma inside a loop", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    SlowDouble + "lemma wrong(i: Int)\n    requires i >= 0\n    ensures slow_double(i) == i * 3\n{}\n\n"
                    + "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        wrong(i)\n        i += 1\n    }\n    return i\n}\n\n"
                    + "fn caller(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    return count(n)\n}\n\n"
                    + "fn needs(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n * 3\n{\n    wrong(n)\n    return slow_double(n)\n}\n",
                    rowToken);
                NotSure(report, "wrong", "ensures slow_double(i) == i * 3", "at the end of the lemma wrong on line 11, column 7");
                Check.True(!Step(report, "count", "lemma call wrong(i)").Proved, "the call of the unproved lemma is not sure");
                Check.True(report.Loops.Where(static l => l.Function == "count").All(static l => l.Proved), "the invariant and decreases need nothing from the lemma");
                Check.True(report.Overflows.Single(static o => o.Function == "count").Proved, "i += 1 needs nothing from the lemma");
                IsProved(report, "count", "ensures result == n");
                IsProved(report, "caller", "ensures result == n");
                NotSure(report, "needs", "ensures result == n * 3", "relies on the lemma call wrong(n)");
            }),
            ("unmet requires", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\nfn f(n: Int) -> Bool\n    ensures result\n{\n    pos(n)\n    return n >= 1\n}\n",
                    rowToken);
                ProofStepVerdict step = Step(report, "f", "lemma call pos(n)");
                Check.True(!step.Proved, "the call is not sure");
                Check.Contains("'requires' is not shown at this call", step.Reason);
                NotSure(report, "f", "ensures result", "relies on the lemma call pos(n)");
            }),
            ("promise caller keeps root lemma call reason", static async rowToken =>
            {
                await Task.Yield();
                VerificationReport report = Verify(
                    "fn guarded(x: Int) -> Int\n    requires x >= 0\n    ensures result == x\n{\n    return x\n}\n\n"
                    + "lemma bad_hint(x: Int)\n    requires x > 10\n    ensures guarded(x) >= 0\n{\n}\n\n"
                    + "fn use_it(x: Int) -> Int\n    requires x >= 0 and x <= 5\n{\n    bad_hint(x)\n    return guarded(x)\n}\n",
                    rowToken);
                PromiseVerdict req = Promise(report, "guarded", "requires x >= 0");
                Check.True(!req.Proved, "requires is not proved");
                Check.Contains("it relies on the lemma call bad_hint(x)", req.Reason);
                Check.DoesNotContain("called from a promise or through a function value", req.Reason);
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
    private static Task Lemma_step_verification_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plain arithmetic", A_lemma_with_an_empty_body_proves_plain_arithmetic),
                ("proof assertion", A_proof_assert_inside_a_lemma_is_a_proof_step),
                ("call in a test", A_lemma_call_in_a_test_is_checked_and_used),
            ],
            cancellationToken);

    private static async Task A_lemma_with_an_empty_body_proves_plain_arithmetic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma swap(a: Int, b: Int)\n    ensures a + b == b + a\n{\n}\n", cancellationToken);
        IsProved(report, "swap", "ensures a + b == b + a");
    }

    [Test(Smoke = true)]
    private static async Task Calc_steps_prove_chains_or_report_the_failed_position(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("proved equality chain", "fn spread(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 100 and b >= 0 and b <= 100\n    ensures result == 2 * a + 2 * b\n{\n"
                    + "    calc {\n        (a + b) * 2\n        == a * 2 + b * 2\n        == 2 * a + 2 * b\n    }\n    return (a + b) * 2\n}\n", static report =>
            {
                Check.True(Step(report, "spread", "step 1: (a + b) * 2 == a * 2 + b * 2").Proved, "step 1");
                Check.True(Step(report, "spread", "step 2: a * 2 + b * 2 == 2 * a + 2 * b").Proved, "step 2");
                IsProved(report, "spread", "ensures result == 2 * a + 2 * b");
            }),
            ("failed second step", "fn f(a: Int) -> Bool\n    requires a >= 0 and a <= 100\n    ensures result\n{\n    calc { a <= a + 1 <= a }\n    return a <= a\n}\n", static report =>
            {
                Check.True(Step(report, "f", "step 1: a <= a + 1").Proved, "step 1 is proved");
                ProofStepVerdict second = Step(report, "f", "step 2: a + 1 <= a");
                Check.True(!second.Proved, "step 2 is not sure");
                Check.Equal(2, second.Position, "position");
                Check.Equal(ProofStepKind.CalcStep, second.Kind, "kind");
            }),
            ("strict and loose comparisons", "fn f(a: Int, b: Int) -> Bool\n    requires a < b\n    ensures result\n{\n    calc { a < b <= b }\n    return a < b\n}\n", static report =>
            {
                IsProved(report, "f", "ensures result");
                Check.True(report.ProofSteps.All(static s => s.Proved), "both steps are proved");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Induction_requires_a_smaller_lemma_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("smaller call", "fn sum_to(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return n + sum_to(n - 1)\n}\n\n"
                    + "lemma grows(n: Int)\n    requires n >= 0\n    ensures sum_to(n) >= n\n    decreases n\n{\n    if n > 0 {\n        grows(n - 1)\n    }\n}\n", static report =>
            {
                IsProved(report, "grows", "ensures sum_to(n) >= n");
                Check.True(Decreases(report, "grows").Proved, "decreases n is proved");
                Check.True(Step(report, "grows", "lemma call grows(n - 1)").Proved, "the call on a smaller value is proved");
            }),
            ("missing decreases", SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n{\n    if n > 0 {\n        same(n - 1)\n    }\n}\n", static report =>
            {
                NotSure(report, "same", "ensures slow_double(n) == n * 2", "it calls itself and has no decreases line");
            }),
            ("non-shrinking call", SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    same(n)\n}\n", static report =>
            {
                Check.True(!Decreases(report, "same").Proved, "same(n) does not go down");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Unfinished_proofs_and_nonterminating_functions_are_not_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<VerificationReport> CheckReport)[] rows =
        [
            ("proof hole", "lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    ??\n}\n\nfn f(n: Int) -> Bool\n    requires n >= 0\n    ensures result\n{\n    l(n)\n    return n * 2 == n + n\n}\n", static report =>
            {
                NotSure(report, "l", "ensures n * 2 == n + n", "the proof hole ?? on line 5, column 5");
                ProofStepVerdict hole = Step(report, "l", "hole ??");
                Check.Equal(ProofStepKind.Hole, hole.Kind, "kind");
                Check.True(!hole.Proved, "a hole is never proved");
                Check.True(!Step(report, "f", "lemma call l(n)").Proved, "a call of an unfinished lemma is not sure");
            }),
            ("function that may not finish", "fn bad(n: Int) -> Int {\n    return bad(n) + 1\n}\n\nlemma absurd(n: Int)\n    ensures bad(n) == bad(n) + 1\n{\n}\n\nfn f(n: Int) -> Int\n    ensures result == 5\n{\n    calc { bad(n) == bad(n) }\n    return 5\n}\n", static report =>
            {
                Check.True(!Promise(report, "absurd", "ensures bad(n) == bad(n) + 1").Proved, "the absurd lemma is not proved");
                Check.Contains("bad, which may not finish", Step(report, "f", "step 1").Reason);
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckReport(Verify(row.Source, cancellationToken));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_proof_assert_inside_a_lemma_is_a_proof_step(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma l(a: Int)\n    requires a > 2\n    ensures a > 1\n{\n    assert a >= 3\n}\n", cancellationToken);
        Check.True(Step(report, "l", "a >= 3").Proved, "the assert step is proved");
        IsProved(report, "l", "ensures a > 1");
    }

    private static async Task A_lemma_call_in_a_test_is_checked_and_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\ntest \"t\" {\n    pos(3)\n    pos(0)\n}\n", cancellationToken);
        Check.True(Step(report, "test \"t\"", "lemma call pos(3)").Proved, "pos(3) is proved");
        Check.True(!Step(report, "test \"t\"", "lemma call pos(0)").Proved, "pos(0) breaks the requires");
    }
}
