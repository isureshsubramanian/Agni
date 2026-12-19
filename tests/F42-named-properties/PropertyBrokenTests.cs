using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyBrokenTests
{
    [Test(Smoke = true)]
    private static async Task Items_in_the_wrong_order_are_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await SampleAsync("broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "misorder", "ensures is_sorted(result) and same_items(result, [a, b])");
    }

    [Test]
    private static async Task A_lost_item_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await SampleAsync("broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "lose_one", "ensures same_items(result, [a, b, c])");
    }

    [Test]
    private static async Task An_added_item_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await SampleAsync("broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "add_one", "ensures same_items(result, [a, b])");
    }

    [Test]
    private static async Task Dropping_the_last_item_of_a_list_is_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(
            "fn drop_last(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    if values.length == 0 {\n        return values\n    }\n    return values[0..values.length - 1]\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotProved(report, "drop_last", "ensures same_items(result, values)");
    }

    [Test]
    private static async Task Giving_back_an_unsorted_input_is_never_proved_sorted(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(
            "fn keep(values: List<Int>) -> List<Int>\n    ensures is_sorted(result)\n{\n    return values\n}\n", cancellationToken).ConfigureAwait(false);
        NotProved(report, "keep", "ensures is_sorted(result)");
    }

    [Test]
    private static async Task A_sort_that_misses_its_swap_is_not_proved(CancellationToken cancellationToken)
    {
        string sample = await SampleAsync("insertion-sort", cancellationToken).ConfigureAwait(false);
        string wrong = sample.Replace("            mut xs.set(j - 1, t)\n", string.Empty, StringComparison.Ordinal);
        Check.True(!string.Equals(sample, wrong, StringComparison.Ordinal), "the swap line was removed");
        VerificationReport report = Verify(wrong, cancellationToken);
        NotProved(report, "insertion_sort", "ensures is_sorted(result) and same_items(result, values)");
        Check.True(report.Loops.Any(static l => !l.Proved && l.Promise.Text.Contains("same_items(xs, values)", StringComparison.Ordinal)), "the same_items invariant is not kept");
    }
}
