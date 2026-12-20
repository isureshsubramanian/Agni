using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyProvedTests
{
    [Test(Smoke = true)]
    private static async Task Insertion_sort_is_proved_for_supported_numeric_types(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("integers", The_insertion_sort_sample_is_proved_in_order_and_with_the_same_items),
            ("bytes", PropertyAnyTypeTests.A_sort_of_bytes_is_proved_like_the_whole_number_sort),
            ("range type", PropertyAnyTypeTests.A_sort_of_a_range_type_is_proved),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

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

    [Test(Smoke = true)]
    private static async Task Same_items_is_proved_through_preserving_operations(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("identity", Giving_back_the_input_keeps_the_same_items),
            ("two calls", Same_items_carries_through_two_calls),
            ("swap", Swapping_two_items_keeps_the_same_items),
            ("copy loop", Copying_item_by_item_keeps_the_same_items),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Giving_back_the_input_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn same(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    return values\n}\n", cancellationToken);
        IsProved(report, "same", "ensures same_items(result, values)");
    }

    private static async Task Same_items_carries_through_two_calls(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn same(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    return values\n}\n\n"
            + "fn twice(values: List<Int>) -> List<Int>\n    ensures same_items(values, result)\n{\n    let first = same(values)\n    return same(first)\n}\n",
            cancellationToken);
        IsProved(report, "twice", "ensures same_items(values, result)");
    }

    private static async Task Swapping_two_items_keeps_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn swap(values: List<Int>, a: Int, b: Int) -> List<Int>\n    requires 0 <= a and a < values.length and 0 <= b and b < values.length\n    ensures same_items(result, values)\n{\n"
            + "    var xs = values\n    let t = xs[a]\n    mut xs.set(a, xs[b])\n    mut xs.set(b, t)\n    return xs\n}\n",
            cancellationToken);
        IsProved(report, "swap", "ensures same_items(result, values)");
    }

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
    private static async Task List_properties_prove_order_and_length_facts(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("append in order", Adding_an_item_not_smaller_than_the_rest_keeps_the_order),
            ("ordered neighbours", A_sorted_input_gives_ordered_neighbours),
            ("same length", Same_items_means_the_same_length),
            ("ordered pair", Two_numbers_put_in_order_are_sorted_with_the_same_items),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Adding_an_item_not_smaller_than_the_rest_keeps_the_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn add(values: List<Int>, x: Int) -> List<Int>\n    requires is_sorted(values)\n    requires forall v in values: v <= x\n    ensures is_sorted(result)\n{\n"
            + "    var xs = values\n    mut xs.push(x)\n    return xs\n}\n",
            cancellationToken);
        IsProved(report, "add", "ensures is_sorted(result)");
    }

    private static async Task A_sorted_input_gives_ordered_neighbours(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn first_two(values: List<Int>) -> Bool\n    requires is_sorted(values) and values.length >= 2\n    ensures result\n{\n    return values[0] <= values[1]\n}\n",
            cancellationToken);
        IsProved(report, "first_two", "ensures result");
    }

    private static async Task Same_items_means_the_same_length(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn same_length(a: List<Int>, b: List<Int>) -> Bool\n    requires same_items(a, b)\n    ensures result\n{\n    return a.length == b.length\n}\n",
            cancellationToken);
        IsProved(report, "same_length", "ensures result");
    }

    private static async Task Two_numbers_put_in_order_are_sorted_with_the_same_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn order(a: Int, b: Int) -> List<Int>\n    ensures is_sorted(result) and same_items(result, [a, b])\n{\n    if a <= b {\n        return [a, b]\n    }\n    return [b, a]\n}\n",
            cancellationToken);
        IsProved(report, "order", "ensures is_sorted(result) and same_items(result, [a, b])");
    }

    [Test]
    private static async Task Sorted_requires_is_checked_on_written_lists(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, bool Proved)[] rows =
        [
            ("sorted list", "fn low(values: List<Int>) -> Int\n    requires is_sorted(values) and values.length > 0\n{\n    return values[0]\n}\n\nfn main() {\n    print(\"{low([1, 2, 2, 7])}\")\n}\n", true),
            ("unsorted list", "fn low(values: List<Int>) -> Int\n    requires is_sorted(values) and values.length > 0\n{\n    return values[0]\n}\n\nfn main() {\n    print(\"{low([3, 1])}\")\n}\n", false),
        ];
        foreach (var (label, source, proved) in rows)
        {
            try
            {
                VerificationReport report = Verify(source, cancellationToken);
                const string Promise = "requires is_sorted(values) and values.length > 0";
                if (proved)
                {
                    IsProved(report, "low", Promise);
                }
                else
                {
                    NotProved(report, "low", Promise);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }
}
