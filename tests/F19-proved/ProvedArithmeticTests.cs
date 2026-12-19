using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedArithmeticTests
{
    [Test(Smoke = true)]
    private static Task Arithmetic_proof_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("bounded addition", Addition_with_bounds_is_proved_and_cannot_overflow),
                ("bounded operations", Bounded_arithmetic_is_proved),
                ("signed division and remainder", Signed_quotients_and_remainders_follow_runtime_rules),
                ("Boolean search", True_and_false_values_are_proved_by_search),
            ],
            cancellationToken);

    private static async Task Addition_with_bounds_is_proved_and_cannot_overflow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result == amount + 25\n    ensures result > amount\n{\n    return amount + 25\n}\n",
            cancellationToken);
        IsProved(report, "add_fee", "ensures result == amount + 25");
        IsProved(report, "add_fee", "ensures result > amount");
        AllOverflowsProved(report, "add_fee");
    }

    private static async Task Bounded_arithmetic_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("bounded subtraction",
                    "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result >= 0\n    ensures result < balance\n{\n    return balance - amount\n}\n",
                    [
                        new("withdraw", "ensures result >= 0"),
                        new("withdraw", "ensures result < balance")
                    ], OverflowFunction: "withdraw"),
                new("fixed multiplier",
                    "fn triple(n: Int) -> Int\n    requires n >= -1000 and n <= 1000\n    ensures result == n + n + n\n    ensures result <= 3000\n{\n    let k = 3\n    return n * k\n}\n",
                    [
                        new("triple", "ensures result == n + n + n"),
                        new("triple", "ensures result <= 3000")
                    ], OverflowFunction: "triple"),
                new("bounded negation",
                    "fn flip(x: Int) -> Int\n    requires x > -9_223_372_036_854_775_807\n    ensures result + x == 0\n{\n    return -x\n}\n",
                    [
                        new("flip", "ensures result + x == 0")
                    ], OverflowFunction: "flip"),
                new("successive assignments",
                    "fn steps(a: Int) -> Int\n    requires a >= 0 and a <= 100\n    ensures result == 2 * a + 7\n{\n    var total = a\n    total += a\n    total = total + 10\n    total -= 3\n    return total\n}\n",
                    [
                        new("steps", "ensures result == 2 * a + 7")
                    ], OverflowFunction: "steps"),
                new("conditional negation",
                    "fn size(x: Int) -> Int\n    requires x > -1000 and x < 1000\n    ensures result >= 0\n    ensures result == x or result == -x\n{\n    if x < 0 {\n        return -x\n    }\n    return x\n}\n",
                    [
                        new("size", "ensures result >= 0"),
                        new("size", "ensures result == x or result == -x")
                    ]),
            ],
            cancellationToken);
    }

    private static async Task Signed_quotients_and_remainders_follow_runtime_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("division rounds toward zero",
                    "fn half(n: Int) -> Int\n    ensures result * 2 <= n or n < 0\n    ensures n <= result * 2 + 1 or n < 0\n    ensures result * 2 >= n or n > 0\n    ensures result * 2 - 1 <= n or n > 0\n{\n    return n / 2\n}\n",
                    [
                        new("half", "ensures result * 2 <= n or n < 0"),
                        new("half", "ensures n <= result * 2 + 1 or n < 0"),
                        new("half", "ensures result * 2 >= n or n > 0"),
                        new("half", "ensures result * 2 - 1 <= n or n > 0", "the promise's own arithmetic may overflow or divide by zero")
                    ], OverflowFunction: "half"),
                new("remainder follows dividend sign",
                    "fn digit(n: Int) -> Int\n    ensures result > -10 and result < 10\n    ensures result <= 0 or n > 0\n    ensures result >= 0 or n < 0\n{\n    return n % 10\n}\n",
                    [
                        new("digit", "ensures result > -10 and result < 10"),
                        new("digit", "ensures result <= 0 or n > 0"),
                        new("digit", "ensures result >= 0 or n < 0")
                    ]),
                new("overflow inside a promise",
                    "fn big(x: Int) -> Int\n    requires x >= 9_000_000_000_000_000_000\n    ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807\n{\n    return x\n}\n",
                    [
                        new("big", "ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807", "the promise's own arithmetic may overflow or divide by zero")
                    ]),
            ],
            cancellationToken);
    }

    private static async Task True_and_false_values_are_proved_by_search(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn both(a: Bool, b: Bool) -> Bool\n    ensures result == (a and b)\n    ensures not result or a\n{\n    if a {\n        return b\n    }\n    return false\n}\n\n"
            + "fn either(a: Bool, b: Bool) -> Bool\n    ensures result == (b or a)\n{\n    return a or b\n}\n",
            cancellationToken);
        IsProved(report, "both", "ensures result == (a and b)");
        IsProved(report, "both", "ensures not result or a");
        IsProved(report, "either", "ensures result == (b or a)");
    }
}
