using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyBrokenTests
{
    [Test(Smoke = true)]
    private static async Task Broken_properties_have_real_counterexamples(CancellationToken cancellationToken)
    {
        (string Label, string Sample, (string Function, string Promise, string? Shown)[] Verdicts)[] rows =
        [
            ("misordered integers", "broken", [("misorder", "ensures is_sorted(result) and same_items(result, [a, b])", null)]),
            ("lost integer", "broken", [("lose_one", "ensures same_items(result, [a, b, c])", null)]),
            ("added integer", "broken", [("add_one", "ensures same_items(result, [a, b])", null)]),
            ("lost text or record", "any-type-broken", [("lose_name", "ensures same_items(result, values)", null), ("lose_line", "ensures same_items(result, values)", null)]),
            ("added boolean", "any-type-broken", [("add_flag", "ensures same_items(result, values)", null)]),
            ("misordered decimals and bytes", "any-type-broken", [("keep_prices", "ensures is_sorted(result)", null), ("misorder_bytes", "ensures is_sorted(result) and same_items(result, [a, b])", "a = 1, b = 0")]),
            ("different texts", "any-type-broken", [("other_names", "ensures same_items(values, result)", null)]),
            ("misordered text sort", "text-broken", [("sort_names_backwards", "ensures is_sorted(result) and same_items(result, values)", "values = ["), ("keep_names", "ensures is_sorted(result)", null)]),
        ];
        foreach (var (label, sample, verdicts) in rows)
        {
            try
            {
                VerificationReport report = await ReplayAsync(await SampleAsync(sample, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                foreach (var (function, promise, shown) in verdicts)
                {
                    IsBroken(report, function, promise);
                    if (shown is not null)
                    {
                        Check.Contains(shown, ProvedKit.Promise(report, function, promise).Counterexample!.Shown);
                    }
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task False_list_promises_do_not_prove(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("discarded item", Dropping_the_last_item_of_a_list_is_never_proved),
            ("unsorted input", Giving_back_an_unsorted_input_is_never_proved_sorted),
            ("missing swap", A_sort_that_misses_its_swap_is_not_proved),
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

    private static async Task Dropping_the_last_item_of_a_list_is_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(
            "fn drop_last(values: List<Int>) -> List<Int>\n    ensures same_items(result, values)\n{\n    if values.length == 0 {\n        return values\n    }\n    return values[0..values.length - 1]\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotProved(report, "drop_last", "ensures same_items(result, values)");
    }

    private static async Task Giving_back_an_unsorted_input_is_never_proved_sorted(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(
            "fn keep(values: List<Int>) -> List<Int>\n    ensures is_sorted(result)\n{\n    return values\n}\n", cancellationToken).ConfigureAwait(false);
        NotProved(report, "keep", "ensures is_sorted(result)");
    }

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
