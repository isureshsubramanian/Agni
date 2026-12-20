using Agni.Obligations;
using Agni.Tests.Bounded;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ListItemFieldTests
{
    private const string Shop =
        "type Qty = Int where value >= 0 and value <= 10_000\n\n"
        + "type Cents = Int where value >= 0 and value <= 100_000_000\n\n"
        + "record Line {\n    quantity: Qty\n    price_cents: Cents\n    note: Int\n}\n\n";

    private const string Total =
        "fn total(items: List<Line>) -> Int\n    requires items.length <= 1000\n{\n"
        + "    var sum = 0\n    var i = 0\n"
        + "    while i < items.length\n        invariant i >= 0 and i <= items.length\n        invariant sum >= 0 and sum <= i * 1_000_000_000_000\n    {\n"
        + "        sum = sum + items[i].quantity * items[i].price_cents\n        i = i + 1\n    }\n    return sum\n}\n\n";

    [Test(Smoke = true)]
    private static Task List_item_field_proofs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("bounded products in a loop", A_loop_adding_products_of_list_item_fields_is_proved),
                ("field rules", A_for_loop_item_keeps_its_field_rules),
                ("unbounded field", A_product_with_a_field_without_limits_stays_not_sure),
                ("overflowing product", A_product_of_list_item_fields_that_really_overflows_is_broken),
            ],
            cancellationToken);

    private static async Task A_loop_adding_products_of_list_item_fields_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Shop + Total, cancellationToken);
        ObligationResult[] inside = [.. report.Results.Where(static r =>
            string.Equals(r.Obligation.Function, "total", StringComparison.Ordinal) && r.Obligation.Kind != ObligationKind.Requires)];
        Check.True(inside.Length >= 5, "total has its invariants and arithmetic checks");
        Check.True(inside.All(static r => r.Proved), "every invariant and arithmetic check of total is Proved");
        AllOverflowsProved(report, "total");
        EveryProofPassesTheKernel(report);
        Check.True(report.Results.Any(static r => r.Proved && r.Certificate!.Contains(" mulbound ", StringComparison.Ordinal)), "a certificate uses mulbound");
    }

    private static async Task A_for_loop_item_keeps_its_field_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Shop + "fn last_value(items: List<Line>) -> Int {\n    var kept = 0\n    for item in items {\n        kept = item.quantity * item.price_cents\n    }\n    return kept\n}\n",
            cancellationToken);
        AllOverflowsProved(report, "last_value");
        EveryProofPassesTheKernel(report);
    }

    private static async Task A_product_with_a_field_without_limits_stays_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Shop + "fn first(items: List<Line>) -> Int {\n    if items.length > 0 {\n        return items[0].quantity * items[0].note\n    }\n    return 0\n}\n",
            cancellationToken);
        IReadOnlyList<OverflowVerdict> overflows = [.. Overflows(report, "first").Where(static o => o.Operation.Operation == Agni.Core.CoreOperation.MultiplyInt)];
        Check.Equal(1, overflows.Count, "one multiplication");
        Check.True(Overflows(report, "first").Where(static o => o.Operation.Operation == Agni.Core.CoreOperation.ListGet).Count(static o => o.Proved) == 2, "both items[0] under 'items.length > 0' are proved inside the list");
        Check.True(!overflows[0].Proved, "note has no limits, so quantity * note may overflow");
        Check.True(!overflows[0].IsBroken, "no inputs were found that break it");
    }

    private static async Task A_product_of_list_item_fields_that_really_overflows_is_broken(CancellationToken cancellationToken)
    {
        string source =
            "type Big = Int where value >= 0 and value <= 10_000_000_000\n\n"
            + "record Line {\n    quantity: Big\n    price: Big\n}\n\n"
            + "fn main() {\n    let items = [Line(quantity: 10_000_000_000, price: 10_000_000_000)]\n    var kept = 0\n"
            + "    for item in items {\n        kept = item.quantity * item.price\n    }\n    print(\"{kept}\")\n}\n";
        VerificationReport report = await BoundedKit.PlainAsync(source, cancellationToken).ConfigureAwait(false);
        OverflowVerdict product = Overflows(report, "main").Single(static o => o.Operation.Operation == Agni.Core.CoreOperation.MultiplyInt);
        Check.True(product.IsBroken, "10_000_000_000 * 10_000_000_000 overflows: " + product.Reason);
        Check.Contains("whole-number overflow in 10000000000 * 10000000000", product.Counterexample!.Stop);
    }
}
