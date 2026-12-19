using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Functions;

internal static class ReachedChecksTests
{
    private const string Helpers =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n\n"
        + "fn scale(n: Int) -> Int\n    requires n >= -100 and n <= 100\n{\n    return -(n * 3 - 1)\n}\n\n";

    [Test]
    private static async Task Checks_reached_through_public_calls(CancellationToken cancellationToken)
    {
        (string Label, string Source, string CompileName, string Function, string Reason,
            string ParityName, string Output, bool CheckWithoutValueCall)[] cases =
        [
            (
                "Direct call through a helper",
                Helpers
                    + "fn pass_on(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return add_fee(amount)\n}\n\n"
                    + Intent("Charges an amount.") + "pub fn charge(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return pass_on(amount)\n}\n\n"
                    + "fn main() {\n    print(\"{charge(5)} {scale(4)}\")\n}\n",
                "d280reach", "add_fee", "add_fee is reached from pub charge through pass_on, so its proved check stays",
                "d280same", "30 -11\n", false),
            (
                "Indirect call through a function value",
                Helpers
                    + "type Small = Int where value >= 1 and value <= 9\n\n"
                    + "fn next(n: Small) -> Int {\n    return n + 1\n}\n\n"
                    + "fn apply(f: fn(Small) -> Int, x: Small) -> Int {\n    return f(x)\n}\n\n"
                    + Intent("Runs a step.") + "pub fn step(x: Small) -> Int {\n    return apply(dummy, x)\n}\n\n"
                    + "fn dummy(x: Small) -> Int {\n    return 0\n}\n\n"
                    + "fn main() {\n    let f: fn(Small) -> Int = next\n    print(\"{f(5)} {step(2)} {scale(4)}\")\n}\n",
                "d280value", "next", "next is used as a value and a reached function calls a value, so its proved check stays",
                "d280valuesame", "6 0 -11\n", true),
        ];
        await FunctionRows.RunAsync(
            cases,
            static row => row.Label,
            static async (row, token) =>
            {
                Dictionary<string, int> checkedCalls = await CompiledTests
                    .CheckedArithmeticCallsAsync(row.CompileName, row.Source, token).ConfigureAwait(false);
                Check.Equal(1, checkedCalls[row.Function], row.Reason);
                Check.Equal(0, checkedCalls["scale"], "scale is called only by main, so its proved checks are left out");
                await BehaviourKit.SameAsInterpreterAsync(row.ParityName, row.Source, row.Output, 0, null, token)
                    .ConfigureAwait(false);
                if (row.CheckWithoutValueCall)
                {
                    string noValueCall = row.Source.Replace("return apply(dummy, x)", "return dummy(x)", StringComparison.Ordinal);
                    Dictionary<string, int> without = await CompiledTests
                        .CheckedArithmeticCallsAsync("d280novalue", noValueCall, token).ConfigureAwait(false);
                    Check.Equal(0, without["next"], "when no reached function calls a value, next is reached only from main and drops its proved check");
                }
            },
            cancellationToken).ConfigureAwait(false);
    }
}
