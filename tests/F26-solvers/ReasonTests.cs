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
            ("f1_square_wrong promise", "not sure", "false-at-small-values", "it is false for a = 1, b = 1", "D-426"),
            ("w01_cube_minus_x_mod3 promise", "Proved", "", "proved", "F26-2, proved by a remainder split"),
            ("w19_odd_square promise", "Proved", "", "proved", "F26-2, proved by a remainder split"),
            ("f26_false_divisor_at_most promise", "not sure", "false-at-small-values", "it is false for a = 0, b = 1", "D-439"),
            ("square_not_always_divisible promise", "not sure", "false-at-small-values", "it is false for a = 1, b = 2", "D-439"),
            ("requires_overflow promise", "not sure", "solver-no-proof", "no sum-of-squares proof found", "a stopped requires cannot establish a witness"),
            ("c1_pugh promise", "Proved", "", "proved", "F26-4, proved by branching and cutting planes"),
            ("g9_nine_unknowns promise", "not sure", "solver-too-many-unknowns", "too many unknowns for the algebra solver: 9 (most 8)", "D-425"),
            ("g5_schur promise", "not sure", "solver-out-of-steps", "the algebra solver ran out of steps", "D-443"),
            ("range_witness promise", "not sure", "false-at-small-values", "it is false for x = 12", "a bounded range supplies a valid witness"),
            ("range_parent_rule promise", "Proved", "", "proved", "a value outside the parent rule cannot be a witness"),
            ("range_child_rule promise", "Proved", "", "proved", "a value outside the child rule cannot be a witness"),
            ("helper_witness promise", "not sure", "false-at-small-values", "it is false for x = 2", "a stopped helper cannot be a witness"),
            ("helper_requires_witness promise", "not sure", "false-at-small-values", "it is false for x = 2", "requires can call a helper"),
            ("range_and_helper promise", "not sure", "false-at-small-values", "it is false for x = 12", "a range input reaches a nested helper"),
            ("variable_division promise", "not sure", "division-variable-divisor", "it divides by a value that is not a fixed number", "the division has a word code"),
            ("residue_large promise", "not sure", "residue-too-many-cases", "the remainder split has too many cases", "the remainder split exceeds the combination limit"),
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
                Check.True(entry.Says.StartsWith("at the end of the lemma " + entry.Function.Split(' ')[0] + " on line ", StringComparison.Ordinal),
                    label + " names the end of the lemma, which has no return: " + entry.Says);
            }
        }
    }
}
