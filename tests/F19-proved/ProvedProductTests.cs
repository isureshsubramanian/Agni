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
    private static async Task A_product_of_two_range_typed_values_is_proved_to_fit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Inventory, cancellationToken);
        IsProved(report, "line_value", "ensures result >= 0 and result <= 100000000000000");
        AllOverflowsProved(report, "line_value");
        EveryProofPassesTheKernel(report);
        Check.True(report.Results.Any(static r => r.Proved && r.Certificate!.Contains(" mulbound ", StringComparison.Ordinal)), "a certificate uses mulbound");
    }

    [Test]
    private static async Task A_square_with_limits_from_requires_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn square(x: Int) -> Int\n    requires x >= 0 and x <= 1000\n    ensures result >= 0 and result <= 1000000\n{\n    return x * x\n}\n",
            cancellationToken);
        IsProved(report, "square", "ensures result >= 0 and result <= 1000000");
        AllOverflowsProved(report, "square");
        EveryProofPassesTheKernel(report);
    }

    [Test]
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

    [Test]
    private static async Task Limits_found_through_sums_and_steps_are_used(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn shifted(a: Int, b: Int) -> Int\n    requires a >= 0 and a < 100 and b > 0 and b <= a + 5\n    ensures result <= 10400\n{\n    let c = a + 1\n    return c * b\n}\n",
            cancellationToken);
        IsProved(report, "shifted", "ensures result <= 10400");
        AllOverflowsProved(report, "shifted");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task A_product_with_only_the_whole_number_limits_keeps_its_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn scale(q: Int, p: Int) -> Int\n    requires q >= 0 and q <= 1000 and p >= 0\n{\n    return q * p\n}\n",
            cancellationToken);
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "scale");
        Check.Equal(1, overflows.Count, "one multiplication");
        Check.True(!overflows[0].Proved, "q * p may overflow when p is large");
        Check.Contains("non-linear arithmetic, which Agni cannot prove yet", overflows[0].Reason);
    }

    [Test]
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
