using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class SolverScaleTests
{
    private const string Larger = "F26-6 (larger problems, D-425)";

    [Test]
    private static async Task Larger_problems_are_proved_within_eight_unknowns_and_degree_eight(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("scale", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("g2_three_quartic", Today.Proved, Works),
            new("e1_chain_five", Today.Proved, Works),
            new("g1_seven_unknowns", Today.Proved, Larger),
            new("g3_degree_eight", Today.Proved, Larger),
            new("g4_chain_long", Today.Proved, Larger),
            new("e2_chain_eight", Today.Proved, Larger),
            new("c6_cubes_zero", Today.Proved, Larger + ", a smaller basis after rounding fails (D-439)"),
            new("g5_schur", Today.NotSure, "Schur needs a proof the solver does not find within degree 8", "solver-out-of-steps"),
        ];
        CheckRows(report, rows);
        string stored = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F26-solvers", "Samples", "f26-scale-c6.certificate"), cancellationToken).ConfigureAwait(false);
        ObligationResult c6 = report.Results.Single(static r => r.Proved && r.Obligation.Function == "c6_cubes_zero" && r.Obligation.Kind == ObligationKind.Ensures);
        Check.Equal(stored.ReplaceLineEndings("\n"), c6.Certificate!, "the c6 certificate is the same text on every machine");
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
