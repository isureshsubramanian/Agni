using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class LemmaCircleTests
{
    private const string EvenOdd =
        "fn even(n: Int) -> Bool\n    requires n >= 0\n    ensures result or not result\n    decreases n\n{\n    if n == 0 {\n        return true\n    }\n    return odd(n - 1)\n}\n\n"
        + "fn odd(n: Int) -> Bool\n    requires n >= 0\n    ensures result or not result\n    decreases n\n{\n    if n == 0 {\n        return false\n    }\n    return even(n - 1)\n}\n";

    [Test(Smoke = true)]
    private static async Task Functions_in_a_circle_with_shrinking_decreases_are_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(EvenOdd, cancellationToken);
        IsProved(report, "even", "ensures result or not result");
        IsProved(report, "odd", "ensures result or not result");
        Check.True(Decreases(report, "even").Proved, "decreases n in even is proved");
        Check.True(Decreases(report, "odd").Proved, "decreases n in odd is proved");
    }

    [Test]
    private static async Task A_call_around_the_circle_that_does_not_shrink_is_named(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(EvenOdd.Replace("return even(n - 1)", "return even(n)", StringComparison.Ordinal), cancellationToken);
        LoopVerdict odd = Decreases(report, "odd");
        Check.True(!odd.Proved, "decreases n in odd is not proved");
        Check.Equal(LoopFailure.Shrink, odd.Failure, "which part failed");
        Check.Contains("does not shrink: it may not get smaller at the call on line 20", odd.Reason);
        NotSure(report, "odd", "ensures result or not result", "does not shrink");
        NotSure(report, "even", "ensures result or not result", "it calls itself through odd, whose 'decreases n' does not shrink");
    }

    [Test]
    private static async Task A_circle_with_a_function_without_decreases_is_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(EvenOdd.Replace("    ensures result or not result\n    decreases n\n{\n    if n == 0 {\n        return false", "    ensures result or not result\n{\n    if n == 0 {\n        return false", StringComparison.Ordinal), cancellationToken);
        NotSure(report, "even", "ensures result or not result", "every function in that circle needs a decreases line");
        NotSure(report, "odd", "ensures result or not result", "every function in that circle needs a decreases line");
    }

    [Test]
    private static async Task Lemmas_that_call_each_other_follow_the_same_rule(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Lemmas =
            "lemma up(n: Int)\n    requires n >= 0\n    ensures n + 1 > n\n    decreases n\n{\n    if n > 0 {\n        down(n - 1)\n    }\n}\n\n"
            + "lemma down(n: Int)\n    requires n >= 0\n    ensures n + 2 > n\n    decreases n\n{\n    if n > 0 {\n        up(n - 1)\n    }\n}\n";
        VerificationReport report = Verify(Lemmas, cancellationToken);
        IsProved(report, "up", "ensures n + 1 > n");
        IsProved(report, "down", "ensures n + 2 > n");
        VerificationReport stuck = Verify(Lemmas.Replace("        up(n - 1)", "        up(n)", StringComparison.Ordinal), cancellationToken);
        Check.True(!Decreases(stuck, "down").Proved, "decreases n in down is not proved");
        NotSure(stuck, "up", "ensures n + 1 > n", "down, which may not finish");
    }
}
