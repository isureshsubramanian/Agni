using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Proved;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class IdentityTests
{
    [Test(Smoke = true)]
    private static async Task Identities_stay_proved_and_false_identities_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("identities", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("i1_square_of_sum", Today.Proved, Works),
            new("i2_diff_squares", Today.Proved, Works),
            new("i3_cube_of_sum", Today.Proved, Works),
            new("i4_sophie_germain", Today.Proved, Works),
            new("i5_brahmagupta", Today.Proved, Works),
            new("i6_seven_names", Today.Proved, Works),
            new("i7_power_ten", Today.Proved, Works),
            new("i8_with_hypotheses", Today.Proved, Works),
            new("f1_square_wrong", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 1, b = 1"),
            new("f2_diff_wrong", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 0, b = 1"),
            new("f3_cube_wrong", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 1, b = 1"),
            new("f4_off_by_one", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 1"),
            new("b1", Today.Broken, MustRefuse, Says: "a = 1, b = -1"),
        ];
        CheckRows(report, rows);
        VerificationReport again = await VerifySampleAsync("identities", cancellationToken).ConfigureAwait(false);
        Check.Equal(
            string.Join("\n", report.Results.Select(static r => r.Obligation.Function + " " + r.Proved + " " + r.Certificate)),
            string.Join("\n", again.Results.Select(static r => r.Obligation.Function + " " + r.Proved + " " + r.Certificate)),
            "the same verdicts and certificates on a second run");
    }

    [Test]
    private static async Task Asserts_are_checked_as_proof_steps_and_asserts_in_ordinary_code_are_reported(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("steps", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("s1_assert_step", Today.Proved, Works),
            new("s2_assert_wrong", Today.NotSure, MustRefuse, Says: "it relies on 'assert (a + b) * (a + b) == a * a + b * b'"),
            new("twice", Today.Proved, Works),
            new("s3_uses_twice", Today.Proved, Works),
        ];
        CheckRows(report, rows);
        foreach ((string function, bool proved, string says) in (ValueTuple<string, bool, string>[])
        [
            ("s1_assert_step", true, "proved"),
            ("s2_assert_wrong", false, "the branch search ran out of steps"),
        ])
        {
            ProofStepVerdict step = report.ProofSteps.Single(s => string.Equals(s.Function, function, StringComparison.Ordinal));
            Check.Equal(proved, step.Proved, function + " step; reason: " + step.Reason);
            Check.Contains(says, step.Reason);
        }

        IReadOnlyList<JsonRow> json = await VerifyJsonAsync("steps", cancellationToken).ConfigureAwait(false);
        JsonRow wrongStep = json.Single(static row => row.Function.StartsWith("s2_assert_wrong step ", StringComparison.Ordinal));
        Check.Equal("not sure", wrongStep.Verdict, "a failed branch search leaves the proof step open");
        Check.Equal("branch-out-of-steps", wrongStep.Code, "verify JSON gives the proof step a branch reason code");

        Check.True(
            report.Results.Any(static r => r.Obligation.Function == "twice" && r.Obligation.Kind == ObligationKind.InnerCheck && r.Proved),
            "twice's assert is proved because the lemma s3_uses_twice calls it (D-358)");
        foreach ((string function, string verdict) in (ValueTuple<string, string>[])[("f26_example", "Proved"), ("f26_example_wrong", "Broken")])
        {
            AssertVerdict found = report.Asserts.Single(a => string.Equals(a.Function, function, StringComparison.Ordinal));
            Check.Equal(verdict, found.IsBroken ? "Broken" : found.Proved ? "Proved" : "not sure", function + ": verify reports an assert in ordinary code (D-426); reason: " + found.Reason);
            Check.True(!report.ProofSteps.Any(s => s.Function == function), function + ": an assert in ordinary code is not a proof step");
            Check.True(ProvedKit.Overflows(report, function).All(static o => o.Proved), function + ": every operation of the assert is proved to fit");
        }
    }
}
