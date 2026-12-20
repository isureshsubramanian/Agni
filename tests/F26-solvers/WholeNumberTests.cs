using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class WholeNumberTests
{
    private const string Remainders = "F26-2 (remainder split)";

    private const string UnknownDivisor = "F26-5 (unknown divisor)";

    private const string Branching = "F26-3 (branching x <= k or x >= k + 1)";

    private const string SubTerm = "F26-3 (split on a bounded sub-term)";

    [Test]
    private static async Task Remainder_facts_are_proved_by_remainder_splits_and_false_ones_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("remainders", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("w04_sum_of_multiples", Today.Proved, Works),
            new("w12_mod_range", Today.Proved, Works),
            new("w16_mod_of_sum", Today.Proved, Works),
            new("w17_div_mul", Today.Proved, Works),
            new("b3", Today.Proved, Works),
            new("b4", Today.Proved, Works),
            new("w13fn", Today.Proved, Works),
            new("w01_cube_minus_x_mod3", Today.Proved, Remainders),
            new("w02_consecutive_even", Today.Proved, Remainders),
            new("w03_even_square", Today.Proved, Remainders),
            new("w13_square_mod4", Today.Proved, Remainders),
            new("w19_odd_square", Today.Proved, Remainders),
            new("w20_parity_eq", Today.Proved, Remainders),
            new("w21_multiple_of_four_is_even", Today.Proved, Remainders),
            new("w22_two_squares_mod4", Today.Proved, Remainders),
            new("w23_divisor_twelve", Today.Proved, Remainders),
            new("w24_even_square_quotient", Today.Proved, Remainders),
            new("w25_three_squares_mod8", Today.Proved, Remainders),
            new("f21_false_mod", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 1"),
            new("f22_false_div", Today.NotSure, MustRefuse, "residue-no-proof", "the remainder split could not rule out a case"),
            new("f24_false_odd_square", Today.NotSure, MustRefuse, "solver-out-of-steps"),
            new("f26_false_cube_mod4", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 2"),
            new("f27_false_two_squares", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 1, b = 1"),
            new("b2", Today.Broken, MustRefuse),
            new("f22fn", Today.Broken, MustRefuse),
        ];
        CheckRows(report, rows);
    }

    [Test]
    private static async Task Products_of_whole_numbers_are_proved_by_rounding_cases_or_branching_and_false_ones_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("products", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("w09_neighbours", Today.Proved, Works),
            new("w10_nonzero_square", Today.Proved, Works),
            new("w11_small_range_roots", Today.Proved, Works),
            new("e5_strict_round", Today.Proved, Works),
            new("w07_no_root_two", Today.Proved, Branching),
            new("w08_product_one", Today.Proved, Branching),
            new("w26_no_root_three", Today.Proved, Branching),
            new("w27_product_minus_one", Today.Proved, Branching),
            new("w28_square_between", Today.Proved, Branching),
            new("w29_product_two", Today.Proved, Branching),
            new("d3_square_is_one", Today.Proved, Branching),
            new("w30_sum_range_roots", Today.Proved, SubTerm),
            new("f23_false_neighbours", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 1"),
            new("f30_false_sum_range", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = 2, y = 1"),
            new("f31_false_product_two", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 2, b = 1"),
            new("f32_false_square", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for x = -2"),
            new("f23fn", Today.Broken, MustRefuse, Says: "x = 1"),
        ];
        CheckRows(report, rows);
    }

    [Test]
    private static async Task Divisibility_by_a_fixed_number_or_an_unknown_divisor_is_proved_and_false_ones_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("divisibility", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("m2_mod_shift", Today.Proved, Works),
            new("e4_multiple", Today.Proved, UnknownDivisor),
            new("w05_divides_transitive", Today.Proved, UnknownDivisor),
            new("e3_div_fixed", Today.Proved, UnknownDivisor),
            new("e6_double_multiple", Today.Proved, UnknownDivisor),
            new("e7_divisor_at_most", Today.Proved, UnknownDivisor),
            new("e8_negative_divisor", Today.Proved, UnknownDivisor),
            new("f25_false_divides", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 1, b = 1, c = 2"),
            new("f26_false_divisor_at_most", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 0, b = 1"),
            new("f27_false_shifted", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 0, b = 2, c = 1"),
            new("f28_false_sum_divisor", Today.NotSure, MustRefuse, "false-at-small-values", "it is false for a = 0, b = 1, c = 1"),
        ];
        CheckRows(report, rows);
    }
}
