using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedCallTests
{
    private const string Double =
        "fn double(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n * 2\n{\n    return n + n\n}\n\n";

    [Test(Smoke = true)]
    private static async Task A_call_is_judged_by_the_promises_of_the_function_called(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Double + "fn quadruple(n: Int) -> Int\n    requires n >= 0 and n <= 500\n    ensures result == n * 4\n{\n    return double(double(n))\n}\n",
            cancellationToken);
        IsProved(report, "quadruple", "ensures result == n * 4");
        IsProved(report, "double", "requires n >= 0 and n <= 1000");
    }

    [Test]
    private static async Task Only_the_promise_of_the_function_called_is_used_not_its_body(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn seven() -> Int\n    ensures result > 5\n{\n    return 7\n}\n\nfn above_five() -> Int\n    ensures result > 5\n{\n    return seven()\n}\n\n"
            + "fn exactly_seven() -> Int\n    ensures result == 7\n{\n    return seven()\n}\n",
            cancellationToken);
        IsProved(report, "above_five", "ensures result > 5");
        NotSure(report, "exactly_seven", "ensures result == 7", "could not rule out");
    }

    [Test]
    private static async Task Requires_is_proved_at_every_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result == balance - amount\n{\n    return balance - amount\n}\n\n"
            + "fn main() {\n    let a = withdraw(10, 3)\n    let b = withdraw(a, 7)\n    print(\"{b}\")\n}\n",
            cancellationToken);
        IsProved(report, "withdraw", "requires amount > 0");
        IsProved(report, "withdraw", "requires amount <= balance");
    }

    [Test]
    private static async Task A_call_that_may_break_requires_leaves_it_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string source = "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n{\n    return balance - amount\n}\n\n"
            + "fn pay(total: Int) -> Int\n    requires total >= 0 and total <= 100\n{\n    return withdraw(total, 5)\n}\n";
        VerificationReport report = Verify(source, cancellationToken);
        IsProved(report, "withdraw", "requires amount > 0");
        NotSure(report, "withdraw", "requires amount <= balance", "the call on " + Position(source, "withdraw(total") + " in pay");
    }

    [Test]
    private static async Task The_same_call_twice_gives_the_same_answer(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn score(n: Int) -> Int {\n    return n\n}\n\nfn twice(n: Int) -> Int\n    ensures result == score(n)\n{\n    return score(n)\n}\n",
            cancellationToken);
        IsProved(report, "twice", "ensures result == score(n)");
    }

    [Test]
    private static async Task A_mut_argument_is_known_only_by_the_promises_after_the_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn bump(mut n: Int)\n    requires n >= 0 and n < 100\n    ensures n >= 1 and n <= 100\n{\n    n += 1\n}\n\n"
            + "fn start() -> Int\n    ensures result >= 1 and result <= 100\n{\n    var count = 5\n    bump(mut count)\n    return count\n}\n",
            cancellationToken);
        IsProved(report, "bump", "ensures n >= 1 and n <= 100");
        IsProved(report, "start", "ensures result >= 1 and result <= 100");
        IsProved(report, "bump", "requires n >= 0 and n < 100");
    }
}
