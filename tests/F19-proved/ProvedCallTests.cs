using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedCallTests
{
    private const string Double =
        "fn double(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n * 2\n{\n    return n + n\n}\n\n";

    [Test(Smoke = true)]
    private static Task Callee_promise_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nested calls", A_call_is_judged_by_the_promises_of_the_function_called),
                ("callee contracts", Calls_are_checked_against_callee_promises),
            ],
            cancellationToken);

    private static async Task A_call_is_judged_by_the_promises_of_the_function_called(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Double + "fn quadruple(n: Int) -> Int\n    requires n >= 0 and n <= 500\n    ensures result == n * 4\n{\n    return double(double(n))\n}\n",
            cancellationToken);
        IsProved(report, "quadruple", "ensures result == n * 4");
        IsProved(report, "double", "requires n >= 0 and n <= 1000");
    }

    private static async Task Calls_are_checked_against_callee_promises(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string MaybeTooLittle = "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n{\n    return balance - amount\n}\n\n"
            + "fn pay(total: Int) -> Int\n    requires total >= 0 and total <= 100\n{\n    return withdraw(total, 5)\n}\n";
        CheckProofCases(
            [
                new("promise versus implementation",
                    "fn seven() -> Int\n    ensures result > 5\n{\n    return 7\n}\n\nfn above_five() -> Int\n    ensures result > 5\n{\n    return seven()\n}\n\n"
                    + "fn exactly_seven() -> Int\n    ensures result == 7\n{\n    return seven()\n}\n",
                    [
                        new("above_five", "ensures result > 5"),
                        new("exactly_seven", "ensures result == 7", "could not rule out")
                    ]),
                new("repeated call",
                    "fn score(n: Int) -> Int {\n    return n\n}\n\nfn twice(n: Int) -> Int\n    ensures result == score(n)\n{\n    return score(n)\n}\n",
                    [
                        new("twice", "ensures result == score(n)")
                    ]),
                new("mutated argument",
                    "fn bump(mut n: Int)\n    requires n >= 0 and n < 100\n    ensures n >= 1 and n <= 100\n{\n    n += 1\n}\n\n"
                    + "fn start() -> Int\n    ensures result >= 1 and result <= 100\n{\n    var count = 5\n    bump(mut count)\n    return count\n}\n",
                    [
                        new("bump", "ensures n >= 1 and n <= 100"),
                        new("start", "ensures result >= 1 and result <= 100"),
                        new("bump", "requires n >= 0 and n < 100")
                    ]),
                new("possibly invalid call",
                    MaybeTooLittle,
                    [
                        new("withdraw", "requires amount > 0"),
                        new("withdraw", "requires amount <= balance", "the call on " + Position(MaybeTooLittle, "withdraw(total") + " in pay"),
                    ]),
                new("promise calling functions with their own promises",
                    "type Amount = Int where value >= 0 and value <= 1000000\n\ntype Rate = Int where value >= 0 and value <= 10000\n\nrecord Bill {\n    sub: Int\n    off: Int\n    tax: Int\n}\n\nchoice Cut {\n    NoCut\n    Half\n}\n\n"
                    + "fn tax(amount: Amount, rate: Rate) -> Int\n    ensures result * 10000 <= amount * rate + 5000\n{\n    return (amount * rate + 5000) / 10000\n}\n\n"
                    + "fn off(amount: Amount, cut: Cut) -> Int\n    ensures result >= 0 and result <= amount\n    ensures match cut {\n        NoCut => result == 0\n        Half => result * 2 <= amount\n    }\n{\n    return match cut {\n        NoCut => 0\n        Half => amount / 2\n    }\n}\n\n"
                    + "fn price(sub: Amount, cut: Cut, rate: Rate) -> Bill\n    ensures result.off == off(result.sub, cut)\n    ensures result.tax == tax(result.sub - result.off, rate)\n{\n    let o = off(sub, cut)\n    let t = tax(sub - o, rate)\n    return Bill(sub: sub, off: o, tax: t)\n}\n",
                    [
                        new("price", "ensures result.off == off(result.sub, cut)", "it depends on a promise that calls a function with its own promises"),
                        new("price", "ensures result.tax == tax(result.sub - result.off, rate)", "it depends on a promise that calls a function with its own promises"),
                    ]),
                new("requires at repeated calls",
                    "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result == balance - amount\n{\n    return balance - amount\n}\n\n"
                    + "fn main() {\n    let a = withdraw(10, 3)\n    let b = withdraw(a, 7)\n    print(\"{b}\")\n}\n",
                    [
                        new("withdraw", "requires amount > 0"),
                        new("withdraw", "requires amount <= balance"),
                    ]),
            ],
            cancellationToken);
    }
}
