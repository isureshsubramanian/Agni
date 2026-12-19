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
    private static Task Mutual_recursion_measure_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("functions", Mutual_calls_require_a_shrinking_measure),
                ("lemmas", Lemmas_that_call_each_other_follow_the_same_rule),
            ],
            cancellationToken);

    private static async Task Mutual_calls_require_a_shrinking_measure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string MissingDecreases = "every function in that circle needs a decreases line";
        const string Ensures = "ensures result or not result";
        (string Label, string Source, string? OddReason, string? EvenReason, string? ShrinkReason)[] rows =
        [
            ("both calls shrink", EvenOdd, null, null, null),
            ("call does not shrink",
             EvenOdd.Replace("return even(n - 1)", "return even(n)", StringComparison.Ordinal),
             "does not shrink", "it calls itself through odd, whose 'decreases n' does not shrink",
             "does not shrink: it may not get smaller at the call on line 20"),
            ("missing decreases line",
             EvenOdd.Replace("    ensures result or not result\n    decreases n\n{\n    if n == 0 {\n        return false", "    ensures result or not result\n{\n    if n == 0 {\n        return false", StringComparison.Ordinal),
             MissingDecreases, MissingDecreases, null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = Verify(row.Source, cancellationToken);
                if (row.OddReason is string oddReason && row.EvenReason is string evenReason)
                {
                    if (row.ShrinkReason is string shrinkReason)
                    {
                        LoopVerdict odd = Decreases(report, "odd");
                        Check.True(!odd.Proved, "decreases n in odd is not proved");
                        Check.Equal(LoopFailure.Shrink, odd.Failure, "which part failed");
                        Check.Contains(shrinkReason, odd.Reason);
                    }

                    NotSure(report, "odd", Ensures, oddReason);
                    NotSure(report, "even", Ensures, evenReason);
                }
                else
                {
                    IsProved(report, "even", Ensures);
                    IsProved(report, "odd", Ensures);
                    Check.True(Decreases(report, "even").Proved, "decreases n in even is proved");
                    Check.True(Decreases(report, "odd").Proved, "decreases n in odd is proved");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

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
