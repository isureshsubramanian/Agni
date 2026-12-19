using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Solvers.SolversKit;

namespace Agni.Tests.Solvers;

internal static class WholeNumberTests
{
    private const string Remainders = "not sure until F26-2 (remainder split)";

    private const string Branching = "not sure until F26-3 (branching x <= k or x >= k + 1)";

    private const string UnknownDivisor = "not sure until F26-5 (unknown divisor)";

    [Test]
    private static async Task Remainder_facts_are_proved_today_or_wait_for_F26_2_and_false_ones_are_never_proved(CancellationToken cancellationToken)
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
            new("w01_cube_minus_x_mod3", Today.NotSure, Remainders, "solver-no-proof"),
            new("w02_consecutive_even", Today.NotSure, Remainders, "solver-no-proof"),
            new("w03_even_square", Today.NotSure, Remainders, "solver-no-proof"),
            new("w13_square_mod4", Today.NotSure, Remainders, "solver-no-proof"),
            new("w19_odd_square", Today.NotSure, Remainders, "solver-out-of-steps"),
            new("w20_parity_eq", Today.NotSure, Remainders, "solver-no-proof"),
            new("f21_false_mod", Today.NotSure, MustRefuse, "solver-no-proof"),
            new("f22_false_div", Today.NotSure, MustRefuse, "", "the prover found a case it could not rule out"),
            new("f24_false_odd_square", Today.NotSure, MustRefuse, "solver-out-of-steps"),
            new("b2", Today.Broken, MustRefuse),
            new("f22fn", Today.Broken, MustRefuse),
        ];
        CheckRows(report, rows);
    }

    [Test]
    private static async Task Products_of_whole_numbers_are_proved_today_or_wait_for_F26_3_and_false_ones_are_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("products", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("w09_neighbours", Today.Proved, Works),
            new("w10_nonzero_square", Today.Proved, Works),
            new("w11_small_range_roots", Today.Proved, Works),
            new("e5_strict_round", Today.Proved, Works),
            new("w07_no_root_two", Today.NotSure, Branching, "solver-no-proof"),
            new("w08_product_one", Today.NotSure, Branching, "solver-no-proof"),
            new("f23_false_neighbours", Today.NotSure, MustRefuse, "solver-no-proof"),
            new("f23fn", Today.Broken, MustRefuse, Says: "x = 1"),
        ];
        CheckRows(report, rows);
    }

    [Test]
    private static async Task Divisibility_by_a_fixed_number_is_proved_and_by_an_unknown_divisor_waits_for_F26_5(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifySampleAsync("divisibility", cancellationToken).ConfigureAwait(false);
        Row[] rows =
        [
            new("m2_mod_shift", Today.Proved, Works),
            new("e4_multiple", Today.NotSure, UnknownDivisor, "solver-no-proof"),
            new("w05_divides_transitive", Today.NotSure, UnknownDivisor, "", Limits.Division),
            new("e3_div_fixed", Today.NotSure, UnknownDivisor, "", Limits.Division),
            new("f25_false_divides", Today.NotSure, MustRefuse, "solver-no-proof"),
        ];
        CheckRows(report, rows);
    }
}
