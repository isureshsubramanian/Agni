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
    private static async Task A_helper_a_pub_function_calls_keeps_its_proved_checks(CancellationToken cancellationToken)
    {
        string source = Helpers
            + "fn pass_on(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return add_fee(amount)\n}\n\n"
            + Intent("Charges an amount.") + "pub fn charge(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000\n{\n    return pass_on(amount)\n}\n\n"
            + "fn main() {\n    print(\"{charge(5)} {scale(4)}\")\n}\n";
        Dictionary<string, int> checkedCalls = await CompiledTests.CheckedArithmeticCallsAsync("d280reach", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, checkedCalls["add_fee"], "add_fee is reached from pub charge through pass_on, so its proved check stays");
        Check.Equal(0, checkedCalls["scale"], "scale is called only by main, so its proved checks are left out");
        await BehaviourKit.SameAsInterpreterAsync("d280same", source, "30 -11\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_function_value_a_pub_function_may_call_keeps_its_proved_checks(CancellationToken cancellationToken)
    {
        string source = Helpers
            + "type Small = Int where value >= 1 and value <= 9\n\n"
            + "fn next(n: Small) -> Int {\n    return n + 1\n}\n\n"
            + "fn apply(f: fn(Small) -> Int, x: Small) -> Int {\n    return f(x)\n}\n\n"
            + Intent("Runs a step.") + "pub fn step(x: Small) -> Int {\n    return apply(dummy, x)\n}\n\n"
            + "fn dummy(x: Small) -> Int {\n    return 0\n}\n\n"
            + "fn main() {\n    let f: fn(Small) -> Int = next\n    print(\"{f(5)} {step(2)} {scale(4)}\")\n}\n";
        Dictionary<string, int> checkedCalls = await CompiledTests.CheckedArithmeticCallsAsync("d280value", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, checkedCalls["next"], "next is used as a value and a reached function calls a value, so its proved check stays");
        Check.Equal(0, checkedCalls["scale"], "scale is called only by main, so its proved checks are left out");
        await BehaviourKit.SameAsInterpreterAsync("d280valuesame", source, "6 0 -11\n", 0, null, cancellationToken).ConfigureAwait(false);
        string noValueCall = source.Replace("return apply(dummy, x)", "return dummy(x)", StringComparison.Ordinal);
        Dictionary<string, int> without = await CompiledTests.CheckedArithmeticCallsAsync("d280novalue", noValueCall, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, without["next"], "when no reached function calls a value, next is reached only from main and drops its proved check");
    }
}
