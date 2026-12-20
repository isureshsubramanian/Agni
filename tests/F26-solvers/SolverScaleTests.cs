using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class SolverScaleTests
{
    private const string Larger = "degree above the D-425 limit";

    [Test]
    private static async Task Solver_supports_larger_problems_within_the_degree_and_work_limits(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("scale", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("g2_three_quartic", Today.Proved, Works),
            new("e1_chain_five", Today.Proved, Works),
            new("g1_seven_unknowns", Today.Proved, Works),
            new("g3_degree_eight", Today.Proved, Works),
            new("g4_chain_long", Today.NotSure, Larger, "solver-too-large"),
            new("g5_schur", Today.NotSure, "deterministic work limit", "solver-out-of-steps"),
            new("e2_chain_eight", Today.Proved, Works),
        ];
        CheckRows(report, rows);
    }

    [Test]
    private static async Task Hand_written_splits_and_a_range_over_the_cases_limit_are_proved_by_remainder_splits(CancellationToken cancellationToken)
    {
        Task<IReadOnlyList<JsonRow>>[] runs = [.. ((string[])["slow-w18", "slow-manual", "slow-manual2"]).Select(s => VerifyJsonAsync(s, cancellationToken))];
        foreach (string sample in (string[])["slow-w18", "slow-manual", "slow-manual2"])
        {
            VerificationReport report = await VerifySampleAsync(sample, cancellationToken).ConfigureAwait(false);
            Check.True(report.SolverWork is > 0 and < 500_000, sample + " solver units: " + report.SolverWork);
        }

        IReadOnlyList<JsonRow>[] results = await Task.WhenAll(runs).ConfigureAwait(false);
        JsonRow[] all = [.. results.SelectMany(static r => r)];
        const string LastStep = "assert r * r * r - r == 0 or r * r * r - r == 6 or r * r * r - r == -6";
        const string Split = "F26-2 (remainder split)";
        (string Row, string Verdict, string Code, string Says, string Piece)[] rows =
        [
            ("w18_ten_ranges promise", "Proved", "", "proved", Split),
            ("m1_cube_minus_x_mod3 promise", "Proved", "", "proved", Split),
            ("m1_cube_minus_x_mod3 step assert x == 3 * q + r", "Proved", "", "proved", Works),
            ("m1_cube_minus_x_mod3 step assert x * x * x - x == 3 * (9 * q * q * q + 9 * q * q * r + 3 * q * r * r - q) + (r * r * r - r)", "Proved", "", "proved", Works),
            ("m1_cube_minus_x_mod3 step " + LastStep, "Proved", "", "proved", Split),
            ("m3_cube_minus_x_mod3 promise", "Proved", "", "proved", Split),
            ("m3_cube_minus_x_mod3 step assert x == 3 * q + r", "Proved", "", "proved", Works),
            ("m3_cube_minus_x_mod3 step assert r >= -2 and r <= 2", "Proved", "", "proved", Works),
            ("m3_cube_minus_x_mod3 step assert x * x * x - x == 3 * (9 * q * q * q + 9 * q * q * r + 3 * q * r * r - q) + (r * r * r - r)", "Proved", "", "proved", Works),
            ("m3_cube_minus_x_mod3 step " + LastStep, "Proved", "", "proved", Split),
        ];
        Check.SameItems(rows.Select(static r => r.Row).Order(StringComparer.Ordinal), all.Select(static r => r.Function).Order(StringComparer.Ordinal), "every promise and step has one row");
        foreach ((string row, string verdict, string code, string says, string piece) in rows)
        {
            JsonRow found = all.Single(r => r.Function == row);
            string label = row + " (" + piece + ")";
            Check.Equal(verdict, found.Verdict, label + " verdict; reason: " + found.Says);
            Check.Equal(code, found.Code, label + " reason code");
            Check.Contains(says, found.Says);
        }
    }
}
