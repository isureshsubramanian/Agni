using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class IntegerLinearTests
{
    [Test]
    private static async Task Linear_systems_with_no_whole_number_solution_are_proved_and_ones_with_a_solution_never_are(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("linear", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("w06_no_half", Today.Proved, Works),
            new("w14_cutting_plane", Today.Proved, Works),
            new("w15_cutting_plane_2d", Today.Proved, Works),
            new("c2_parity_three_vars", Today.Proved, Works),
            new("c3_strip", Today.Proved, Works),
            new("c4_between", Today.Proved, Works),
            new("c1_pugh", Today.Proved, "F26-4, proved by branching and cutting planes"),
            new("c5_has_solution", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 2, y = 1"),
            new("c6_fraction_and_whole", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 0, y = 1"),
            new("c5fn", Today.Broken, MustRefuse, Says: "x = 2, y = 1"),
        ];
        CheckRows(report, rows);
    }
}
