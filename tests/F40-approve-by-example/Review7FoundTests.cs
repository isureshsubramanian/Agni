using System.Globalization;
using Agni.Fallbacks;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Examples;

internal static class Review7FoundTests
{
    private static string Twice =>
        "pub type Small = Int where value >= 5 and value <= 9\n\n" + Intent("Doubles a small quantity.")
        + "pub fn twice(q: Small) -> Int\n    ensures result == q * 2\n{\n    return q * 2\n}\n";

    [Test(FullGate = true)]
    private static async Task Example_inputs_keep_the_rule_of_a_range_typed_parameter(CancellationToken cancellationToken)
    {
        ExampleFunction twice = Only(await ExamplesAsync(Twice, cancellationToken).ConfigureAwait(false), "twice");
        Check.True(twice.Cases.Count > 0, "twice has examples: " + twice.Reason);
        foreach (ExampleCase example in twice.Cases)
        {
            long q = long.Parse(example.Inputs[0].Text, CultureInfo.InvariantCulture);
            Check.True(q >= 5 && q <= 9, example.Id + " shows q = " + example.Inputs[0].Text + ", which a Small can never hold");
        }
    }

    [Test(FullGate = true)]
    private static async Task A_yes_to_an_example_with_a_range_typed_parameter_is_saved(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-r7range");
        await kit.WriteAsync("twice.agni", Twice, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "twice.agni", "--answer", ((await FullIdAsync(kit, "twice.agni", "twice-1", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "the answer is saved: " + result.Output + result.Error);
        Check.Contains(("  SAVED       " + (await FullIdAsync(kit, "twice.agni", "twice-1", cancellationToken).ConfigureAwait(false)) + "  q = "), result.Output);
    }

    [Test(FullGate = true)]
    private static async Task A_function_that_gives_back_a_list_gets_examples_now_that_lists_compare_with_equals(CancellationToken cancellationToken)
    {
        string source = Intent("Counts up to n.")
            + "pub fn upto(n: Int) -> List<Int>\n    requires n >= 0 and n <= 3\n    ensures result.length == n\n{\n    var xs: List<Int> = []\n    for i in 0..n {\n        mut xs.push(i)\n    }\n    return xs\n}\n";
        ExampleFunction upto = Only(await ExamplesAsync(source, cancellationToken).ConfigureAwait(false), "upto");
        Check.True(upto.Cases.Count > 0, "upto has examples, but: " + upto.Reason);
    }
}
