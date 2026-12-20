using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedProductTests
{
    private const string Inventory =
        "type Quantity = Int where value >= 0 and value <= 1000000\n\n"
        + "type Price = Int where value >= 0 and value <= 100000000\n\n"
        + "fn line_value(quantity: Quantity, price: Price) -> Int\n    ensures result >= 0 and result <= 100000000000000\n{\n    return quantity * price\n}\n\n";

    [Test(Smoke = true)]
    private static Task Product_bound_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("range-typed operands", A_product_of_two_range_typed_values_is_proved_to_fit),
                ("requires and arithmetic", Bounds_from_requires_and_arithmetic_prove_products),
                ("signed endpoints", Negative_and_positive_ranges_give_the_corner_limits_and_no_more),
                ("omitted runtime check", A_proved_product_drops_its_run_time_check),
            ],
            cancellationToken);

    private static async Task A_product_of_two_range_typed_values_is_proved_to_fit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Inventory, cancellationToken);
        IsProved(report, "line_value", "ensures result >= 0 and result <= 100000000000000");
        AllOverflowsProved(report, "line_value");
        EveryProofPassesTheKernel(report);
        Check.True(report.Results.Any(static r => r.Proved && r.Certificate!.Contains(" mulbound ", StringComparison.Ordinal)), "a certificate uses mulbound");
    }

    private static async Task Bounds_from_requires_and_arithmetic_prove_products(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("bounded square",
                    "fn square(x: Int) -> Int\n    requires x >= 0 and x <= 1000\n    ensures result >= 0 and result <= 1000000\n{\n    return x * x\n}\n",
                    [
                        new("square", "ensures result >= 0 and result <= 1000000")
                    ], OverflowFunction: "square", Replay: true),
                new("bounds from a sum",
                    "fn shifted(a: Int, b: Int) -> Int\n    requires a >= 0 and a < 100 and b > 0 and b <= a + 5\n    ensures result <= 10400\n{\n    let c = a + 1\n    return c * b\n}\n",
                    [
                        new("shifted", "ensures result <= 10400")
                    ], OverflowFunction: "shifted", Replay: true),
            ],
            cancellationToken);
    }

    private static async Task Negative_and_positive_ranges_give_the_corner_limits_and_no_more(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn mix(a: Int, b: Int) -> Int\n    requires a >= -50 and a <= 20 and b >= -3 and b <= 7\n    ensures result >= -350 and result <= 150\n{\n    return a * b\n}\n\n"
            + "fn tight(a: Int, b: Int) -> Int\n    requires a >= -50 and a <= 20 and b >= -3 and b <= 7\n    ensures result >= -349\n{\n    return a * b\n}\n\n"
            + "fn both_negative(a: Int, b: Int) -> Int\n    requires a >= -9 and a <= -2 and b >= -4 and b <= -1\n    ensures result >= 2 and result <= 36\n{\n    return a * b\n}\n",
            cancellationToken);
        IsProved(report, "mix", "ensures result >= -350 and result <= 150");
        IsProved(report, "both_negative", "ensures result >= 2 and result <= 36");
        Check.True(!Promise(report, "tight", "ensures result >= -349").Proved, "-50 * 7 = -350 breaks the promise, so it is never proved");
        EveryProofPassesTheKernel(report);
    }

    private static async Task A_proved_product_drops_its_run_time_check(CancellationToken cancellationToken)
    {
        string source = Inventory
            + "fn raw(a: Int, b: Int) -> Int {\n    return a * b\n}\n\n"
            + "fn main() {\n    print(\"{line_value(3, 250)} {raw(4, 5)}\")\n}\n";
        Dictionary<string, int> checkedCalls = await CompiledTests.CheckedArithmeticCallsAsync("d298drop", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, checkedCalls["line_value"], "the proved product in line_value drops its check");
        Check.Equal(1, checkedCalls["raw"], "the product of two values without limits keeps its check");
    }
}
