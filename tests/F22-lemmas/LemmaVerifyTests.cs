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
    private static async Task The_fast_version_equals_the_simple_version_through_a_lemma(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await SampleAsync("fast-equals-simple", cancellationToken).ConfigureAwait(false), cancellationToken);
        IsProved(report, "same_double", "ensures slow_double(n) == n * 2");
        Check.True(Decreases(report, "same_double").Proved, "decreases n is proved");
        IsProved(report, "fast_double", "ensures result == slow_double(n)");
        Check.True(Step(report, "fast_double", "lemma call same_double(n)").Proved, "the lemma call is proved");
        Check.True(report.Overflows.Single(static o => o.Function == "fast_double").Proved, "n * 2 cannot overflow");
    }

    [Test]
    private static async Task Without_the_lemma_call_the_promise_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            SlowDouble + "fn fast_double(n: Int) -> Int\n    requires n >= 0 and n <= 1_000_000\n    ensures result == slow_double(n)\n{\n    return n * 2\n}\n", cancellationToken);
        Check.True(!Promise(report, "fast_double", "ensures result == slow_double(n)").Proved, "it needs the lemma");
    }

    [Test]
    private static async Task A_lemma_with_an_empty_body_proves_plain_arithmetic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma swap(a: Int, b: Int)\n    ensures a + b == b + a\n{\n}\n", cancellationToken);
        IsProved(report, "swap", "ensures a + b == b + a");
    }

    [Test]
    private static async Task A_wrong_lemma_is_not_sure_and_so_is_every_promise_that_relies_on_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            SlowDouble + "lemma wrong(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 3\n    decreases n\n{\n    if n > 0 {\n        wrong(n - 1)\n    }\n}\n\n"
            + "fn triple(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == slow_double(n)\n{\n    wrong(n)\n    return n * 3\n}\n",
            cancellationToken);
        Check.True(!Promise(report, "wrong", "ensures slow_double(n) == n * 3").Proved, "the wrong lemma is not proved");
        NotSure(report, "triple", "ensures result == slow_double(n)", "relies on the lemma call wrong(n)");
        ProofStepVerdict step = Step(report, "triple", "lemma call wrong(n)");
        Check.True(!step.Proved, "the call of a wrong lemma is not sure");
        Check.Contains("the lemma wrong is not proved itself", step.Reason);
        Check.True(report.Promises.All(static p => !p.Reason.Contains("broken", StringComparison.OrdinalIgnoreCase) || p.Proved), "a lemma is never replayed, so nothing is Broken");
    }

    [Test]
    private static async Task A_lemma_call_whose_requires_is_not_shown_is_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\nfn f(n: Int) -> Bool\n    ensures result\n{\n    pos(n)\n    return n >= 1\n}\n",
            cancellationToken);
        ProofStepVerdict step = Step(report, "f", "lemma call pos(n)");
        Check.True(!step.Proved, "the call is not sure");
        Check.Contains("'requires' is not shown at this call", step.Reason);
        NotSure(report, "f", "ensures result", "relies on the lemma call pos(n)");
    }

    [Test(Smoke = true)]
    private static async Task Each_calc_step_is_proved_on_its_own_and_the_chain_gives_a_fact(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn spread(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 100 and b >= 0 and b <= 100\n    ensures result == 2 * a + 2 * b\n{\n"
            + "    calc {\n        (a + b) * 2\n        == a * 2 + b * 2\n        == 2 * a + 2 * b\n    }\n    return (a + b) * 2\n}\n",
            cancellationToken);
        Check.True(Step(report, "spread", "step 1: (a + b) * 2 == a * 2 + b * 2").Proved, "step 1");
        Check.True(Step(report, "spread", "step 2: a * 2 + b * 2 == 2 * a + 2 * b").Proved, "step 2");
        IsProved(report, "spread", "ensures result == 2 * a + 2 * b");
    }

    [Test]
    private static async Task A_wrong_calc_step_is_named_by_its_position(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn f(a: Int) -> Bool\n    requires a >= 0 and a <= 100\n    ensures result\n{\n    calc { a <= a + 1 <= a }\n    return a <= a\n}\n", cancellationToken);
        Check.True(Step(report, "f", "step 1: a <= a + 1").Proved, "step 1 is proved");
        ProofStepVerdict second = Step(report, "f", "step 2: a + 1 <= a");
        Check.True(!second.Proved, "step 2 is not sure");
        Check.Equal(2, second.Position, "position");
        Check.Equal(ProofStepKind.CalcStep, second.Kind, "kind");
    }

    [Test]
    private static async Task A_calc_chain_of_strict_and_loose_steps_concludes_the_strict_relation(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn f(a: Int, b: Int) -> Bool\n    requires a < b\n    ensures result\n{\n    calc { a < b <= b }\n    return a < b\n}\n", cancellationToken);
        IsProved(report, "f", "ensures result");
        Check.True(report.ProofSteps.All(static s => s.Proved), "both steps are proved");
    }

    [Test(Smoke = true)]
    private static async Task Induction_by_a_lemma_calling_itself_on_a_smaller_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn sum_to(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return n + sum_to(n - 1)\n}\n\n"
            + "lemma grows(n: Int)\n    requires n >= 0\n    ensures sum_to(n) >= n\n    decreases n\n{\n    if n > 0 {\n        grows(n - 1)\n    }\n}\n",
            cancellationToken);
        IsProved(report, "grows", "ensures sum_to(n) >= n");
        Check.True(Decreases(report, "grows").Proved, "decreases n is proved");
        Check.True(Step(report, "grows", "lemma call grows(n - 1)").Proved, "the call on a smaller value is proved");
    }

    [Test]
    private static async Task Induction_without_decreases_is_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n{\n    if n > 0 {\n        same(n - 1)\n    }\n}\n",
            cancellationToken);
        NotSure(report, "same", "ensures slow_double(n) == n * 2", "it calls itself and has no decreases line");
    }

    [Test]
    private static async Task Induction_that_does_not_go_down_is_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    same(n)\n}\n",
            cancellationToken);
        Check.True(!Decreases(report, "same").Proved, "same(n) does not go down");
    }

    [Test]
    private static async Task A_hole_leaves_the_lemma_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    ??\n}\n\nfn f(n: Int) -> Bool\n    requires n >= 0\n    ensures result\n{\n    l(n)\n    return n * 2 == n + n\n}\n",
            cancellationToken);
        NotSure(report, "l", "ensures n * 2 == n + n", "the proof hole ?? on line 5, column 5");
        ProofStepVerdict hole = Step(report, "l", "hole ??");
        Check.Equal(ProofStepKind.Hole, hole.Kind, "kind");
        Check.True(!hole.Proved, "a hole is never proved");
        Check.True(!Step(report, "f", "lemma call l(n)").Proved, "a call of an unfinished lemma is not sure");
    }

    [Test]
    private static async Task A_lemma_about_a_function_that_may_not_finish_is_not_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn bad(n: Int) -> Int {\n    return bad(n) + 1\n}\n\nlemma absurd(n: Int)\n    ensures bad(n) == bad(n) + 1\n{\n}\n\nfn f(n: Int) -> Int\n    ensures result == 5\n{\n    calc { bad(n) == bad(n) }\n    return 5\n}\n",
            cancellationToken);
        Check.True(!Promise(report, "absurd", "ensures bad(n) == bad(n) + 1").Proved, "the absurd lemma is not proved");
        Check.Contains("bad, which may not finish", Step(report, "f", "step 1").Reason);
    }

    [Test]
    private static async Task A_proof_assert_inside_a_lemma_is_a_proof_step(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("lemma l(a: Int)\n    requires a > 2\n    ensures a > 1\n{\n    assert a >= 3\n}\n", cancellationToken);
        Check.True(Step(report, "l", "a >= 3").Proved, "the assert step is proved");
        IsProved(report, "l", "ensures a > 1");
    }

    [Test]
    private static async Task A_lemma_call_in_a_test_is_checked_and_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\ntest \"t\" {\n    pos(3)\n    pos(0)\n}\n", cancellationToken);
        Check.True(Step(report, "test \"t\"", "lemma call pos(3)").Proved, "pos(3) is proved");
        Check.True(!Step(report, "test \"t\"", "lemma call pos(0)").Proved, "pos(0) breaks the requires");
    }
}
