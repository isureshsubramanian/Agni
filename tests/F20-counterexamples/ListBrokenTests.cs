using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Proved;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class ListBrokenTests
{
    [Test(Smoke = true)]
    private static Task Replayed_collection_counterexamples(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("displayed int list", A_false_ensures_over_a_list_of_ints_is_broken_with_the_list_shown),
                ("length and items", Integer_lists_replay_with_the_required_length_and_items),
                ("composite inputs", Composite_collection_inputs_replay_with_built_values),
                ("list index checks", Every_list_index_and_slice_in_a_body_gets_its_own_in_range_check),
            ],
            cancellationToken);

    private static async Task Every_list_index_and_slice_in_a_body_gets_its_own_in_range_check(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string? Inputs)[] cases =
        [
            ("index proved under a requires",
                """
                fn third(xs: List<Int>) -> Int
                    requires xs.length >= 3
                {
                    return xs[2]
                }
                """,
                "third", null),
            ("index broken with the smallest list",
                """
                fn third(xs: List<Int>) -> Int {
                    return xs[2]
                }
                """,
                "third", "xs = []"),
            ("slice proved under a requires",
                """
                fn middle(xs: List<Int>, a: Int, b: Int) -> List<Int>
                    requires 0 <= a and a <= b and b <= xs.length
                {
                    return xs[a..b]
                }
                """,
                "middle", null),
            ("slice broken",
                """
                fn head(xs: List<Int>) -> List<Int> {
                    return xs[0..2]
                }
                """,
                "head", "xs = []"),
            ("index in a loop with an invariant",
                """
                fn last(xs: List<Int>) -> Int {
                    var i = 0
                    var kept = 0
                    while i < xs.length
                        invariant 0 <= i and i <= xs.length
                        decreases xs.length - i
                    {
                        kept = xs[i]
                        i = i + 1
                    }
                    return kept
                }
                """,
                "last", null),
            ("index on a list of records",
                """
                record Line {
                    quantity: Int
                }

                fn final_quantity(items: List<Line>) -> Int {
                    return items[items.length - 1].quantity
                }
                """,
                "final_quantity", "items = []"),
            ("set proved under a requires",
                """
                fn put(mut xs: List<Int>)
                    requires xs.length >= 3
                {
                    mut xs.set(2, 0)
                }
                """,
                "put", null),
            ("set broken with the smallest list",
                """
                fn put(mut xs: List<Int>) {
                    mut xs.set(2, 0)
                }
                """,
                "put", "xs = []"),
            ("set in a loop with an invariant",
                """
                fn clear(mut xs: List<Int>) {
                    var i = 0
                    while i < xs.length
                        invariant 0 <= i and i <= xs.length
                        decreases xs.length - i
                    {
                        mut xs.set(i, 0)
                        i = i + 1
                    }
                }
                """,
                "clear", null),
            ("set on a list field of a record",
                """
                record Order {
                    counts: List<Int>
                }

                fn reset_first(mut order: Order) {
                    mut order.counts.set(0, 0)
                }
                """,
                "reset_first", "order = Order(counts: [])"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                OverflowVerdict[] checks = [.. ProvedKit.Overflows(report, row.Function)
                    .Where(static o => o.Operation.Operation is CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListSet)];
                Check.Equal(1, checks.Length, "one in-range check for the list index, slice or set");
                if (row.Inputs is null)
                {
                    Check.True(checks[0].Proved, "the index stays inside the list: " + checks[0].Reason);
                    ProvedKit.EveryProofPassesTheKernel(report);
                }
                else
                {
                    Check.True(checks[0].IsBroken && !checks[0].Proved, "the index can leave the list: " + checks[0].Reason);
                    Check.Equal(row.Inputs, checks[0].Counterexample!.Shown, "the smallest list that breaks it");
                    Check.Contains("its list index is out of range", checks[0].Reason);
                    Check.Contains("Agni stopped the program: list index out of range", checks[0].Counterexample!.Stop);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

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

    private static async Task Integer_lists_replay_with_the_required_length_and_items(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Inputs)[] cases =
        [
            ("empty",
                """
                fn count(xs: List<Int>) -> Int
                    ensures result > 0
                {
                    return xs.length
                }
                """,
                "count", "ensures result > 0", "xs = []"),
            ("constrained items",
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
                "gap", "ensures result < 5", "xs = [5, 0, 7]"),
            ("unconstrained items",
                """
                fn middle(xs: List<Int>) -> Int
                    requires xs.length == 4
                    ensures result != 0
                {
                    return xs[2]
                }
                """,
                "middle", "ensures result != 0", "xs = [0, 0, 0, 0]"),
            ("maximum length",
                """
                fn size(xs: List<Int>) -> Int
                    requires xs.length >= 1000
                    ensures result < 1000
                {
                    return xs.length
                }
                """,
                "size", "ensures result < 1000", "xs = [" + string.Join(", ", Enumerable.Repeat("0", 1000)) + "]"),
            ("quantified requires",
                """
                fn total(xs: List<Int>) -> Int
                    requires forall x in xs: x >= 0
                    ensures result >= 1
                {
                    return xs.length
                }
                """,
                "total", "ensures result >= 1", "xs = []"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                IsBroken(report, row.Function, row.Promise, row.Inputs);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Composite_collection_inputs_replay_with_built_values(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Inputs)[] cases =
        [
            ("list of records",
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
                "first_price", "ensures result > 0", "items = [Item(name: \"\", price: 0)]"),
            ("range-checked field",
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
                "bonus", "ensures result > 1", "items = [Item(price: 1)]"),
            ("record with a list",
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
                "biggest", "ensures result > 0", "basket = Basket(counts: [0, 0], limit: 0)"),
            ("set with distinct items",
                """
                fn how_many(s: Set<Int>) -> Int
                    requires s.length == 3
                    ensures result > 3
                {
                    return s.length
                }
                """,
                "how_many", "ensures result > 3", "s = Set([0, 1, -1])"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                IsBroken(report, row.Function, row.Promise, row.Inputs);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static Task Unconfirmed_and_valid_list_promises(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unconfirmed candidates", Unconfirmed_collection_candidates_stay_not_sure),
                ("promises that hold", Promises_over_lists_that_hold_are_never_broken),
            ],
            cancellationToken);

    private static async Task Unconfirmed_collection_candidates_stay_not_sure(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Reason, bool ExpectNoneBroken)[] cases =
        [
            ("list too long",
                """
                fn size(xs: List<Int>) -> Int
                    requires xs.length > 5000
                    ensures result < 5000
                {
                    return xs.length
                }
                """,
                "size", "ensures result < 5000", "the prover's case needs a list of 5,001 items, and Agni builds at most 1,000 items for a case", false),
            ("invalid list item",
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
                "head", "ensures result > 0", "breaks the rule of Percent", true),
            ("valid list passes",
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
                "first_price", "ensures result >= 1", "the candidate inputs items = [Item(price: 1)] were run and it finished without breaking it", true),
            ("unsupported map",
                """
                fn stock(m: Map<Text, Int>, n: Int) -> Int
                    requires n >= 0 and n <= 10
                    ensures result > n
                {
                    return n
                }
                """,
                "stock", "ensures result > n", "cannot yet build a value of type Map<Text, Int> for m from what the prover found", true),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                if (row.ExpectNoneBroken)
                {
                    NoneBroken(report);
                }

                NotSure(report, row.Function, row.Promise, row.Reason);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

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
}
