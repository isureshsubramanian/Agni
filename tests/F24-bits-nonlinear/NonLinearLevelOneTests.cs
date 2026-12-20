using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Bits;

internal static class NonLinearLevelOneTests
{
    [Test]
    private static async Task Products_of_pairs_squares_and_division_facts_prove_the_level_one_samples(CancellationToken cancellationToken)
    {
        string samples = await BitsKit.SampleAsync("products", cancellationToken).ConfigureAwait(false) + "\n" + await BitsKit.SampleAsync("solver", cancellationToken).ConfigureAwait(false);
        VerificationReport report = Verify(samples, cancellationToken);
        foreach ((string function, string promise, string rule) in (ValueTuple<string, string, string>[])
        [
            ("more_costs_more", "ensures a * c <= b * c", " mul "),
            ("square", "ensures x * x >= 0", " sq "),
            ("two_squares", "ensures 2 * a * b <= a * a + b * b", " sq "),
            ("spread", "ensures a * (b + c) == a * b + a * c", " plin "),
            ("rest", "ensures result < count and result > 0 - count", " divt "),
            ("area", "ensures result >= 1 and result >= w", " mul "),
            ("product_positive", "ensures a * b > 0", " mul "),
            ("grows", "ensures result >= n", " mul "),
            ("expand", "ensures (a + b) * (a + b) == a * a + 2 * a * b + b * b", " plin "),
            ("circle", "ensures x + y >= 5 and x + y <= 7", " mul "),
        ])
        {
            IsProved(report, function, promise);
            Check.True(
                report.Results.Any(r => r.Proved && r.Obligation.Function == function && r.Obligation.Kind == ObligationKind.Ensures && r.Certificate!.Contains(rule, StringComparison.Ordinal)),
                function + " is proved with a" + rule + "step");
        }

        ObligationResult divided = report.Results.Single(static r => r.Obligation.Function == "per_item" && r.Obligation.Kind == ObligationKind.Ensures && r.Obligation.Goal.Text.StartsWith("(and (<= (* (/ total_1 count_2) count_2) total_1)", StringComparison.Ordinal));
        Check.True(divided.Proved && divided.Certificate!.Contains(" divt ", StringComparison.Ordinal), "per_item's promise itself is proved with divt: " + divided.Reason);
        Check.True(Promise(report, "per_item", "ensures result * count <= total and total < (result + 1) * count").Proved, "per_item is Proved once its inputs have limits");
        foreach ((string function, string promise) in (ValueTuple<string, string>[])
        [
            ("chain", "ensures z == x * x * x * x"),
            ("parabola", "ensures x * (10 - x) <= 25"),
            ("bowl", "ensures 5 * a * a + 2 * a * b + 3 * b * b - 4 * a + 6 > 0"),
            ("parrilo", "ensures 2 * x * x * x * x + 2 * x * x * x * y - x * x * y * y + 5 * y * y * y * y >= 0"),
            ("cauchy", "ensures (a * c + b * d) * (a * c + b * d) <= (a * a + b * b) * (c * c + d * d)"),
            ("mix", "ensures result >= 0"),
        ])
        {
            Check.True(!Promise(report, function, promise).Proved, function + " waits for the algebra solver");
        }

        AllOverflowsProved(report, "mix");
        AllOverflowsProved(report, "area");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Level_one_never_proves_a_false_or_whole_number_only_fact(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await BitsKit.SampleAsync("honest", cancellationToken).ConfigureAwait(false), cancellationToken);
        foreach ((string function, string promise) in (ValueTuple<string, string>[])
        [
            ("r5", "ensures x * x > 0"),
            ("r6", "ensures a * c <= b * c"),
            ("r11", "ensures (x * x * x - x) % 3 == 0"),
            ("r14", "ensures x * x * x * x * y * y + x * x * y * y * y * y + 1 >= 3 * x * x * y * y"),
            ("r15", "ensures (a + b) * (a + b) == a * a + b * b"),
            ("r7", "ensures result * y == x"),
            ("r6wide", "ensures a * c <= b * c"),
            ("r7wide", "ensures result * y == x"),
            ("r15fn", "ensures result == a * a + b * b"),
            ("r16", "ensures result << 4 == x * 16"),
            ("r18", "ensures x >= 0"),
        ])
        {
            PromiseVerdict verdict = Promise(report, function, promise);
            Check.True(!verdict.Proved, function + " stays not sure: " + verdict.Reason);
        }

        EveryProofPassesTheKernel(report);
    }
}
