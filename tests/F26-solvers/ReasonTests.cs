using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class ReasonTests
{
    [Test]
    private static async Task Verify_json_gives_each_not_sure_row_its_reason_and_code(CancellationToken cancellationToken)
    {
        IReadOnlyList<JsonRow> found = await VerifyJsonAsync("reasons", cancellationToken).ConfigureAwait(false);
        (string Row, string Verdict, string Code, string Says, string Piece)[] rows =
        [
            ("f1_square_wrong promise", "not sure", "solver-no-proof", "no sum-of-squares proof found; a lemma may help", "F26-7: 'it is false for a = 1, b = 1' (D-426)"),
            ("w01_cube_minus_x_mod3 promise", "Proved", "", "proved", "F26-2, proved by a remainder split"),
            ("w19_odd_square promise", "Proved", "", "proved", "F26-2, proved by a remainder split"),
            ("f26_false_divisor_at_most promise", "not sure", "", "it divides by a value that is not a fixed number", "F26-8"),
            ("c1_pugh promise", "Proved", "", "proved", "F26-4, proved by branching and cutting planes"),
            ("g1_seven_unknowns promise", "not sure", "solver-too-many-unknowns", "too many unknowns for the algebra solver: 7 (most 6)", "F26-6"),
            ("g5_schur promise", "not sure", "solver-precision", "the algebra solver's numeric search lost precision", "F26-6"),
        ];
        Check.SameItems(rows.Select(static r => r.Row).Order(StringComparer.Ordinal), found.Select(static r => r.Function).Order(StringComparer.Ordinal), "every promise has one row");
        foreach ((string row, string verdict, string code, string says, string piece) in rows)
        {
            JsonRow entry = found.Single(r => r.Function == row);
            string label = row + " (" + piece + ")";
            Check.Equal(verdict, entry.Verdict, label + " verdict; reason: " + entry.Says);
            Check.Equal(code, entry.Code, label + " reason code");
            Check.Contains(says, entry.Says);
            if (string.Equals(verdict, "not sure", StringComparison.Ordinal))
            {
                Check.Contains("at the return on line ", entry.Says);
            }
        }
    }
}
