using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Functions;

internal static class ReachedChecksTests
{
    private const string Helpers =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n\n"
        + "fn scale(n: Int) -> Int\n    requires n >= -100 and n <= 100\n{\n    return -(n * 3 - 1)\n}\n\n";

    internal static async Task Checks_reached_through_public_calls(CancellationToken cancellationToken)
    {
        (string Label, string Source, string CompileName, string Function, int Expected, string Reason,
            string ParityName, string Output, bool CheckWithoutValueCall)[] cases =
        [
            (
                "Direct call through a helper",
                Helpers
                    + "fn pass_on(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return add_fee(amount)\n}\n\n"
                    + Intent("Charges an amount.") + "pub fn charge(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return pass_on(amount)\n}\n\n"
                    + "fn main() {\n    print(\"{charge(5)} {scale(4)}\")\n}\n",
                "d280reach", "add_fee", 0, "add_fee is reached only through pub charge's checked entry, so its proved check is left out",
                "d280same", "30 -11\n", false),
            (
                "Indirect call through a function value",
                Helpers
                    + "pub type Small = Int where value >= 1 and value <= 9\n\n"
                    + "fn next(n: Small) -> Int {\n    return n + 1\n}\n\n"
                    + "fn apply(f: fn(Small) -> Int, x: Small) -> Int {\n    return f(x)\n}\n\n"
                    + Intent("Runs a step.") + "pub fn step(x: Small) -> Int {\n    return apply(next, x)\n}\n\n"
                    + "fn dummy(x: Small) -> Int {\n    return 0\n}\n\n"
                    + "fn main() {\n    let f: fn(Small) -> Int = next\n    print(\"{f(5)} {step(2)} {scale(4)}\")\n}\n",
                "d280value", "next", 1, "next is used as a value inside pub step, where it may leave to .NET, so its proved check stays",
                "d280valuesame", "6 3 -11\n", true),
        ];
        await FunctionRows.RunAsync(
            cases,
            static row => row.Label,
            static async (row, token) =>
            {
                Dictionary<string, int> checkedCalls = await CompiledTests
                    .CheckedArithmeticCallsAsync(row.CompileName, row.Source, token).ConfigureAwait(false);
                Check.Equal(row.Expected, checkedCalls[row.Function], row.Reason);
                Check.Equal(0, checkedCalls["scale"], "scale is called only by main, so its proved checks are left out");
                await BehaviourKit.SameAsInterpreterAsync(row.ParityName, row.Source, row.Output, 0, null, token)
                    .ConfigureAwait(false);
                if (row.CheckWithoutValueCall)
                {
                    string noValueCall = row.Source.Replace("return apply(next, x)", "return dummy(x)", StringComparison.Ordinal);
                    Dictionary<string, int> without = await CompiledTests
                        .CheckedArithmeticCallsAsync("d280novalue", noValueCall, token).ConfigureAwait(false);
                    Check.Equal(0, without["next"], "when next is used as a value only by main, no way in from .NET reaches it and it drops its proved check");
                }
            },
            cancellationToken).ConfigureAwait(false);
    }
}
