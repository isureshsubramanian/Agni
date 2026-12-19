using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedArithmeticTests
{
    [Test(Smoke = true)]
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

    [Test]
    private static async Task Subtraction_kept_above_zero_by_requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result >= 0\n    ensures result < balance\n{\n    return balance - amount\n}\n",
            cancellationToken);
        IsProved(report, "withdraw", "ensures result >= 0");
        IsProved(report, "withdraw", "ensures result < balance");
        AllOverflowsProved(report, "withdraw");
    }

    [Test]
    private static async Task Multiplying_by_a_fixed_number_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn triple(n: Int) -> Int\n    requires n >= -1000 and n <= 1000\n    ensures result == n + n + n\n    ensures result <= 3000\n{\n    let k = 3\n    return n * k\n}\n",
            cancellationToken);
        IsProved(report, "triple", "ensures result == n + n + n");
        IsProved(report, "triple", "ensures result <= 3000");
        AllOverflowsProved(report, "triple");
    }

    [Test]
    private static async Task Negation_of_a_number_that_is_not_the_smallest_cannot_overflow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn flip(x: Int) -> Int\n    requires x > -9_223_372_036_854_775_807\n    ensures result + x == 0\n{\n    return -x\n}\n",
            cancellationToken);
        IsProved(report, "flip", "ensures result + x == 0");
        AllOverflowsProved(report, "flip");
    }

    [Test]
    private static async Task Each_branch_of_an_if_is_followed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn size(x: Int) -> Int\n    requires x > -1000 and x < 1000\n    ensures result >= 0\n    ensures result == x or result == -x\n{\n    if x < 0 {\n        return -x\n    }\n    return x\n}\n",
            cancellationToken);
        IsProved(report, "size", "ensures result >= 0");
        IsProved(report, "size", "ensures result == x or result == -x");
    }

    [Test]
    private static async Task Changed_variables_are_followed_step_by_step(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn steps(a: Int) -> Int\n    requires a >= 0 and a <= 100\n    ensures result == 2 * a + 7\n{\n    var total = a\n    total += a\n    total = total + 10\n    total -= 3\n    return total\n}\n",
            cancellationToken);
        IsProved(report, "steps", "ensures result == 2 * a + 7");
        AllOverflowsProved(report, "steps");
    }

    [Test]
    private static async Task Division_rounds_toward_zero_as_running_programs_do(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn half(n: Int) -> Int\n    ensures result * 2 <= n or n < 0\n    ensures n <= result * 2 + 1 or n < 0\n    ensures result * 2 >= n or n > 0\n    ensures result * 2 - 1 <= n or n > 0\n{\n    return n / 2\n}\n",
            cancellationToken);
        IsProved(report, "half", "ensures result * 2 <= n or n < 0");
        IsProved(report, "half", "ensures n <= result * 2 + 1 or n < 0");
        IsProved(report, "half", "ensures result * 2 >= n or n > 0");
        NotSure(report, "half", "ensures result * 2 - 1 <= n or n > 0", "the promise's own arithmetic may overflow or divide by zero");
        AllOverflowsProved(report, "half");
    }

    [Test]
    private static async Task A_remainder_keeps_the_sign_of_the_number_divided(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn digit(n: Int) -> Int\n    ensures result > -10 and result < 10\n    ensures result <= 0 or n > 0\n    ensures result >= 0 or n < 0\n{\n    return n % 10\n}\n",
            cancellationToken);
        IsProved(report, "digit", "ensures result > -10 and result < 10");
        IsProved(report, "digit", "ensures result <= 0 or n > 0");
        IsProved(report, "digit", "ensures result >= 0 or n < 0");
    }

    [Test]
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

    [Test]
    private static async Task Promise_arithmetic_that_can_overflow_when_checked_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn big(x: Int) -> Int\n    requires x >= 9_000_000_000_000_000_000\n    ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807\n{\n    return x\n}\n",
            cancellationToken);
        NotSure(report, "big", "ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807", "the promise's own arithmetic may overflow or divide by zero");
    }
}
