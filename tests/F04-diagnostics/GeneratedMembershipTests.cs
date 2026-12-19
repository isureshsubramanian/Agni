using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Diagnostics;

internal static class GeneratedMembershipTests
{
    [Test]
    private static async Task Verification_names_the_membership_call_and_omits_generated_arithmetic(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f04-membership");
        await kit.WriteAsync("membership.agni",
            """
            record Item {
                sku: Text
            }

            fn has(items: List<Item>, x: Item) -> Bool {
                return items.contains(x)
            }

            fn main() -> Int
                ensures result == 0
            {
                let _ = has([], Item(sku: "A"))
                return 0
            }
            """, cancellationToken).ConfigureAwait(false);

        foreach (string[] options in (string[][])[[], ["--json"]])
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", "membership.agni", .. options]).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, result.Error);
            Check.Contains("items.contains(x)", result.Output);
            Check.Contains("line 6, column 12", result.Output);
            Check.Contains("0 of 0 arithmetic checks proved", result.Output);
            Check.True(!result.Output.Contains("$contains$", StringComparison.Ordinal), result.Output);
            Check.True(!result.Output.Contains("line 1, column 1", StringComparison.Ordinal), result.Output);
        }
    }
}
