using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class FillTests
{
    private const string OpaquePrice =
        """
        fn fair(n: Int) -> Bool {
            if n >= 1 and n <= 100 {
                return true
            }
            return false
        }

        type Price = Int where fair(value)

        record Item {
            price: Price
        }

        """;

    [Test(Smoke = true)]
    private static Task Counterexamples_from_fill_inputs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("composite inputs", Composite_fills_find_and_show_the_breaking_input),
                ("precondition text", Text_from_a_precondition_is_tried_and_only_a_real_failure_is_broken),
                ("large price in a list", A_large_price_in_an_unconstrained_item_is_broken_with_the_list_shown),
            ],
            cancellationToken);

    private static async Task Composite_fills_find_and_show_the_breaking_input(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Inputs)[] cases =
        [
            ("record with text and a ranged field",
                OpaquePrice
                + """
                record Delivery {
                    sku: Text
                    price: Price
                }

                fn receive(delivery: Delivery) -> Int
                    ensures result > 100
                {
                    return delivery.price
                }
                """,
                "receive", "ensures result > 100", """delivery = Delivery(sku: "", price: 1)"""),
            ("upper range edge",
                OpaquePrice
                + """
                fn cheap(items: List<Item>) -> Int
                    requires items.length == 1
                    ensures result < 50
                {
                    return items[0].price
                }
                """,
                "cheap", "ensures result < 50", "items = [Item(price: 100)]"),
            ("requires missed by simple fill",
                """
                record Item {
                    price: Int
                }

                fn bought(items: List<Item>) -> Int
                    requires items.length == 1
                    requires items[0].price >= 1
                    ensures result < 1
                {
                    return items[0].price
                }
                """,
                "bought", "ensures result < 1", "items = [Item(price: 1)]"),
            ("later choice case",
                """
                choice Mark {
                    Low(n: Int)
                    High(n: Int)
                }

                fn weight(items: List<Mark>) -> Int
                    requires items.length == 1
                    ensures result < 0
                {
                    match items[0] {
                        Low(n) => return -1
                        High(n) => return 1
                    }
                }
                """,
                "weight", "ensures result < 0", "items = [High(n: -1)]"),
            ("distinct large set items",
                """
                fn biggest(s: Set<Int>) -> Int
                    requires s.length == 2
                    ensures result < 100
                {
                    var most = 0
                    for x in s {
                        if x > most {
                            most = x
                        }
                    }
                    return most
                }
                """,
                "biggest", "ensures result < 100", "s = Set([9223372036854775807, 0])"),
            ("first fill already breaks",
                """
                record Item {
                    price: Int
                }

                fn zero_price(items: List<Item>) -> Int
                    requires items.length == 2
                    ensures result != 0
                {
                    return items[1].price
                }
                """,
                "zero_price", "ensures result != 0", "items = [Item(price: 0), Item(price: 0)]"),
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

    private static async Task Text_from_a_precondition_is_tried_and_only_a_real_failure_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            fn rejected(sku: Text, location: Text) -> Bool
                requires sku == "BOLT" and location == "A1"
                ensures result
            {
                return sku != "BOLT"
            }

            fn nonempty(sku: Text) -> Bool
                requires sku != ""
                ensures result
            {
                return sku == ""
            }

            fn accepted(sku: Text) -> Bool
                requires sku == "BOLT"
                ensures result
            {
                return compare_text(sku, "BOLT") == 0
            }

            fn contradictory_case(sku: Text) -> Bool
                ensures not result
            {
                return sku == "BOLT" and sku == "NUT"
            }
            """, cancellationToken).ConfigureAwait(false);

        IsBroken(report, "rejected", "ensures result", "sku = \"BOLT\", location = \"A1\"");
        IsBroken(report, "nonempty", "ensures result", "sku = \"a\"");
        NotSure(report, "accepted", "ensures result", "finished without breaking it");
        NotSure(report, "contradictory_case", "ensures not result", "cannot yet build a value of type Text for sku");
    }

    private static async Task A_large_price_in_an_unconstrained_item_is_broken_with_the_list_shown(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            """
            record Item {
                name: Text
                price: Int
            }

            fn first_price(items: List<Item>) -> Int
                requires items.length == 2
                ensures result < 5
            {
                return items[1].price
            }
            """,
            cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(
            report, "first_price", "ensures result < 5", "items = [Item(name: \"" + new string('a', 64) + "\", price: 9223372036854775807), Item(name: \"" + new string('a', 64) + "\", price: 9223372036854775807)]");
        Check.Contains("first_price broke its promise ensures result < 5", verdict.Counterexample!.Stop);
    }

    [Test]
    private static Task Fill_search_constraints(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("valid promises and attempt counts", A_promise_that_holds_is_never_broken_with_any_fill_and_says_how_many_were_tried),
                ("range rules", Every_filled_item_and_field_meets_its_range_rule),
                ("run budget and fairness", The_run_budget_is_respected_and_first_fills_are_never_starved),
            ],
            cancellationToken);

    private static async Task A_promise_that_holds_is_never_broken_with_any_fill_and_says_how_many_were_tried(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            OpaquePrice
            + """
            fn at_least_one(items: List<Item>) -> Int
                requires items.length == 3
                ensures result >= 1
            {
                return items[2].price
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        NotSure(report, "at_least_one", "ensures result >= 1", "the candidate inputs items = [Item(price: 1), Item(price: 1), Item(price: 1)] were run and it finished without breaking it");
        PromiseVerdict verdict = ProvedKit.Promise(report, "at_least_one", "ensures result >= 1");
        Match tried = Regex.Match(verdict.Reason, @"\((\d+) different fills of the items the case does not constrain were tried\)");
        Check.True(tried.Success, "the reason says how many fills were tried: " + verdict.Reason);
        int count = int.Parse(tried.Groups[1].Value, CultureInfo.InvariantCulture);
        Check.True(count > 1 && count <= Counterexamples.MostFills, "fills tried " + count + " are more than one and at most " + Counterexamples.MostFills);
    }

    private static async Task Every_filled_item_and_field_meets_its_range_rule(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            OpaquePrice
            + """
            fn lowest(items: List<Item>) -> Int
                requires items.length == 4
                ensures result >= 1 and result <= 100
            {
                return items[3].price
            }
            """,
            cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        NotSure(report, "lowest", "ensures result >= 1 and result <= 100", "different fills of the items the case does not constrain were tried");
    }

    private static async Task The_run_budget_is_respected_and_first_fills_are_never_starved(CancellationToken cancellationToken)
    {
        const int functions = 40;
        var source = new StringBuilder(OpaquePrice);
        for (int i = 0; i < functions; i++)
        {
            source.Append(CultureInfo.InvariantCulture, $"fn keep_{i}(items: List<Item>) -> Int\n    requires items.length == 1\n    ensures result >= 1\n{{\n    return items[0].price\n}}\n\n");
        }

        VerificationReport report = await VerifyAsync(source.ToString(), cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
        int runs = 0;
        int firstFills = 0;
        int limited = 0;
        foreach (PromiseVerdict verdict in report.Promises.Where(static p => p.Function.StartsWith("keep_", StringComparison.Ordinal)))
        {
            Match tried = Regex.Match(verdict.Reason, @"\((\d+) different fills");
            if (tried.Success)
            {
                runs += int.Parse(tried.Groups[1].Value, CultureInfo.InvariantCulture);
                firstFills++;
            }
            else if (verdict.Reason.Contains("were run and it finished without breaking it", StringComparison.Ordinal))
            {
                runs++;
                firstFills++;
            }

            if (verdict.Reason.Contains("limit of 200 runs", StringComparison.Ordinal))
            {
                limited++;
            }
        }

        Check.Equal(functions, firstFills, "every function had its first fill run");
        Check.Equal(0, limited, "no first fill was starved by the extra fills");
        Check.True(runs <= Counterexamples.MostReplays, "the runs counted " + runs + " are within the budget of " + Counterexamples.MostReplays);
        Check.True(runs > functions, "extra fills used some of the leftover budget: " + runs);
    }
}
