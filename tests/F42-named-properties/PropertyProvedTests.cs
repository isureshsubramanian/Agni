using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyProvedTests
{
    [Test(Smoke = true)]
    private static async Task The_insertion_sort_sample_is_proved_in_order_and_with_the_same_items(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false), cancellationToken);
        IsProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        EverythingProved(report);
    }

    [Test]
    private static async Task Every_building_block_sample_is_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(await SampleAsync("building-blocks", cancellationToken).ConfigureAwait(false), cancellationToken);
        EverythingProved(report);
    }

    [Test]
    private static async Task Giving_back_the_input_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn same(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    return values\n}\n", cancellationToken);
        IsProved(report, "same", "ensures same_items(result, values)");
    }

    [Test]
    private static async Task Same_items_carries_through_two_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn same(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    return values\n}\n\n"
            + "fn twice(values: List<Int>) -> List<Int>\n    ensures same_items(values, result)\n{\n    let first = same(values)\n    return same(first)\n}\n",
            cancellationToken);
        IsProved(report, "twice", "ensures same_items(values, result)");
    }

    [Test(Smoke = true)]
    private static async Task Swapping_two_items_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn swap(values: List<Int>, a: Int, b: Int) -> List<Int>\n    requires 0 <= a and a < values.length and 0 <= b and b < values.length\n    ensures same_items(result, values)\n{\n"
            + "    var xs = values\n    let t = xs[a]\n    mut xs.set(a, xs[b])\n    mut xs.set(b, t)\n    return xs\n}\n",
            cancellationToken);
        IsProved(report, "swap", "ensures same_items(result, values)");
    }

    [Test]
    private static async Task Adding_an_item_not_smaller_than_the_rest_keeps_the_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn add(values: List<Int>, x: Int) -> List<Int>\n    requires is_sorted(values)\n    requires forall v in values: v <= x\n    ensures is_sorted(result)\n{\n"
            + "    var xs = values\n    mut xs.push(x)\n    return xs\n}\n",
            cancellationToken);
        IsProved(report, "add", "ensures is_sorted(result)");
    }

    [Test]
    private static async Task Copying_item_by_item_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn copy(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    var made: List<Int> = []\n    for i in 0..values.length\n"
            + "        invariant made.length == i\n        invariant same_items(made, values[0..i])\n    {\n        mut made.push(values[i])\n    }\n    return made\n}\n",
            cancellationToken);
        IsProved(report, "copy", "ensures same_items(result, values)");
        Check.True(report.Loops.All(static l => l.Proved), "both invariants are proved");
    }

    [Test]
    private static async Task A_sorted_input_gives_ordered_neighbours(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn first_two(values: List<Int>) -> Bool\n    requires is_sorted(values) and values.length >= 2\n    ensures result\n{\n    return values[0] <= values[1]\n}\n",
            cancellationToken);
        IsProved(report, "first_two", "ensures result");
    }

    [Test]
    private static async Task Same_items_means_the_same_length(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn same_length(a: List<Int>, b: List<Int>) -> Bool\n    requires same_items(a, b)\n    ensures result\n{\n    return a.length == b.length\n}\n",
            cancellationToken);
        IsProved(report, "same_length", "ensures result");
    }

    [Test]
    private static async Task Two_numbers_put_in_order_are_sorted_with_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn order(a: Int, b: Int) -> List<Int>\n    ensures is_sorted(result) and same_items(result, [a, b])\n{\n    if a <= b {\n        return [a, b]\n    }\n    return [b, a]\n}\n",
            cancellationToken);
        IsProved(report, "order", "ensures is_sorted(result) and same_items(result, [a, b])");
    }

    [Test]
    private static async Task A_written_sorted_list_meets_a_sorted_requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn low(values: List<Int>) -> Int\n    requires is_sorted(values) and values.length > 0\n{\n    return values[0]\n}\n\nfn main() {\n    print(\"{low([1, 2, 2, 7])}\")\n}\n",
            cancellationToken);
        IsProved(report, "low", "requires is_sorted(values) and values.length > 0");
    }

    [Test]
    private static async Task A_written_unsorted_list_does_not_meet_a_sorted_requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn low(values: List<Int>) -> Int\n    requires is_sorted(values) and values.length > 0\n{\n    return values[0]\n}\n\nfn main() {\n    print(\"{low([3, 1])}\")\n}\n",
            cancellationToken);
        NotProved(report, "low", "requires is_sorted(values) and values.length > 0");
    }
}
