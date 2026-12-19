using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class ListBrokenTests
{
    [Test(Smoke = true)]
    private static async Task A_false_ensures_over_a_list_of_ints_is_broken_with_the_list_shown(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn first(xs: List<Int>) -> Int
                requires xs.length > 0
                ensures result > 0
            {
                return xs[0]
            }
            """,
            cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "first", "ensures result > 0", "xs = [0]");
        Check.Contains("first broke its promise ensures result > 0", verdict.Counterexample!.Stop);
    }

    [Test]
    private static async Task An_empty_list_is_built_when_the_case_has_length_zero(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn count(xs: List<Int>) -> Int
                ensures result > 0
            {
                return xs.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "count", "ensures result > 0", "xs = []");
    }

    [Test]
    private static async Task Items_the_case_constrains_get_the_values_it_asks_for(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn gap(xs: List<Int>) -> Int
                requires xs.length == 3
                requires xs[0] >= 5
                requires xs[2] >= 7
                ensures result < 5
            {
                return xs[0]
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "gap", "ensures result < 5", "xs = [5, 0, 7]");
    }

    [Test]
    private static async Task Items_the_case_says_nothing_about_are_filled_with_zero(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn middle(xs: List<Int>) -> Int
                requires xs.length == 4
                ensures result != 0
            {
                return xs[2]
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "middle", "ensures result != 0", "xs = [0, 0, 0, 0]");
    }

    [Test]
    private static async Task A_list_of_records_is_built_from_simple_items(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            record Item {
                name: Text
                price: Int
            }

            fn first_price(items: List<Item>) -> Int
                requires items.length > 0
                ensures result > 0
            {
                return items[0].price
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "first_price", "ensures result > 0", "items = [Item(name: \"\", price: 0)]");
    }

    [Test]
    private static async Task A_filled_record_item_meets_the_range_rule_of_its_field(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn positive(n: Int) -> Bool {
                return n >= 1
            }

            type Price = Int where positive(value)

            record Item {
                price: Price
            }

            fn bonus(items: List<Item>) -> Int
                requires items.length > 0
                ensures result > 1
            {
                return 1
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "bonus", "ensures result > 1", "items = [Item(price: 1)]");
    }

    [Test]
    private static async Task A_case_that_needs_a_very_long_list_stays_not_sure(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn size(xs: List<Int>) -> Int
                requires xs.length > 5000
                ensures result < 5000
            {
                return xs.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "size", "ensures result < 5000", "the prover's case needs a list of 5,001 items, and Agni builds at most 1,000 items for a case");
    }

    [Test]
    private static async Task A_list_of_the_most_items_is_still_built(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn size(xs: List<Int>) -> Int
                requires xs.length >= 1000
                ensures result < 1000
            {
                return xs.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "size", "ensures result < 1000", "xs = [" + string.Join(", ", Enumerable.Repeat("0", 1000)) + "]");
    }

    [Test]
    private static async Task A_list_whose_item_breaks_a_range_rule_is_not_reported(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn small(n: Int) -> Bool {
                return n >= 1 and n <= 100
            }

            type Percent = Int where small(value)

            fn head(xs: List<Percent>) -> Int
                requires xs.length > 0
                requires xs[0] <= 0
                ensures result > 0
            {
                return xs[0]
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        NotSure(report, "head", "ensures result > 0", "breaks the rule of Percent");
    }

    [Test]
    private static async Task A_list_that_meets_a_forall_requires_is_built_and_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn total(xs: List<Int>) -> Int
                requires forall x in xs: x >= 0
                ensures result >= 1
            {
                return xs.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "total", "ensures result >= 1", "xs = []");
    }

    [Test]
    private static async Task Promises_over_lists_that_hold_are_never_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn first(xs: List<Int>) -> Int
                requires xs.length > 0
                requires xs[0] >= 1
                ensures result > 0
            {
                return xs[0]
            }

            fn count(xs: List<Int>) -> Int
                ensures result >= 0
            {
                return xs.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        Proved.ProvedKit.IsProved(report, "first", "ensures result > 0");
        Proved.ProvedKit.IsProved(report, "count", "ensures result >= 0");
    }

    [Test]
    private static async Task A_record_holding_a_list_gets_a_built_list_inside(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            record Basket {
                counts: List<Int>
                limit: Int
            }

            fn biggest(basket: Basket) -> Int
                requires basket.counts.length == 2
                requires basket.limit >= 0 and basket.limit <= 10
                ensures result > 0
            {
                return basket.counts[1] + basket.limit
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "biggest", "ensures result > 0", "basket = Basket(counts: [0, 0], limit: 0)");
    }

    [Test]
    private static async Task A_set_of_ints_is_built_with_different_items(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn how_many(s: Set<Int>) -> Int
                requires s.length == 3
                ensures result > 3
            {
                return s.length
            }
            """,
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "how_many", "ensures result > 3", "s = Set([0, 1, -1])");
    }

    [Test]
    private static async Task A_filled_list_that_does_not_break_the_promise_stays_not_sure(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn fair(n: Int) -> Bool {
                if n >= 1 {
                    return true
                }
                return false
            }

            type Price = Int where fair(value)

            record Item {
                price: Price
            }

            fn first_price(items: List<Item>) -> Int
                requires items.length > 0
                ensures result >= 1
            {
                return items[0].price
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        NotSure(report, "first_price", "ensures result >= 1", "the candidate inputs items = [Item(price: 1)] were run and it finished without breaking it");
    }

    [Test]
    private static async Task A_map_input_still_cannot_be_built_from_the_prover_case(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn stock(m: Map<Text, Int>, n: Int) -> Int
                requires n >= 0 and n <= 10
                ensures result > n
            {
                return n
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        NotSure(report, "stock", "ensures result > n", "cannot yet build a value of type Map<Text, Int> for m from what the prover found");
    }
}
