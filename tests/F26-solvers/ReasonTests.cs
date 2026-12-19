using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class ReasonTests
{
    [Test]
    private static async Task Verify_json_gives_each_not_sure_row_its_reason_and_code_today(CancellationToken cancellationToken)
    {
        IReadOnlyList<JsonRow> found = await VerifyJsonAsync("reasons", cancellationToken).ConfigureAwait(false);
        (string Row, string Code, string Says, string Piece)[] rows =
        [
            ("f1_square_wrong promise", "solver-no-proof", "no sum-of-squares proof found; a lemma may help", "F26-7: 'it is false for a = 1, b = 1' (D-426)"),
            ("w01_cube_minus_x_mod3 promise", "solver-no-proof", "no sum-of-squares proof found; a lemma may help", "F26-2"),
            ("w19_odd_square promise", "solver-out-of-steps", "the algebra solver ran out of steps", "F26-2"),
            ("w05_divides_transitive promise", "", "it divides by a value that is not a fixed number", "F26-5"),
            ("c1_pugh promise", "", "the prover found a case it could not rule out", "F26-4"),
            ("g1_seven_unknowns promise", "solver-too-many-unknowns", "too many unknowns for the algebra solver: 7 (most 6)", "F26-6"),
            ("g5_schur promise", "solver-precision", "the algebra solver's numeric search lost precision", "F26-6"),
        ];
        Check.SameItems(rows.Select(static r => r.Row).Order(StringComparer.Ordinal), found.Select(static r => r.Function).Order(StringComparer.Ordinal), "every promise has one row");
        foreach ((string row, string code, string says, string piece) in rows)
        {
            JsonRow entry = found.Single(r => r.Function == row);
            string label = row + " (until " + piece + ")";
            Check.Equal("not sure", entry.Verdict, label + " verdict; reason: " + entry.Says);
            Check.Equal(code, entry.Code, label + " reason code");
            Check.Contains(says, entry.Says);
            Check.Contains("at the return on line ", entry.Says);
        }
    }
}
