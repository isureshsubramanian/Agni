using Agni.Core;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Promises.PromiseKit;

namespace Agni.Tests.Promises;

internal static class PromiseBrokenTests
{
    private static readonly string Slashes = new('/', 2);

    [Test(Smoke = true)]
    private static async Task Broken_requires_identifies_the_caller_and_promise(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("requires",
                Withdraw + "fn main() {\n    print(\"{withdraw(10, 3)}\")\n    let left = @withdraw(10, 0)\n    print(\"never {left}\")\n}\n",
                "7\n",
                "the caller broke the promise requires amount > 0 of withdraw"),
            ("second",
                Withdraw + "fn main() {\n    print(\"{@withdraw(10, 11)}\")\n}\n",
                string.Empty,
                "the caller broke the promise requires amount <= balance of withdraw"),
            ("membercall",
                "record Account {\n    balance: Int\n\n    mut fn withdraw(amount: Int)\n        requires amount <= balance\n    {\n        balance -= amount\n    }\n}\n\n"
                + "fn main() {\n    var account = Account(balance: 10)\n    mut account.withdraw(4)\n    print(\"{account.balance}\")\n    mut @account.withdraw(7)\n}\n",
                "6\n",
                "the caller broke the promise requires amount <= balance of Account.withdraw"),
            ("inner",
                "fn positive(n: Int) -> Bool\n    requires n != 0\n{\n    return n > 0\n}\n\n"
                + "fn shift(n: Int) -> Int\n    ensures @positive(result)\n{\n    return n - 1\n}\n\n"
                + "fn main() {\n    print(\"{shift(5)}\")\n    print(\"{shift(1)}\")\n}\n",
                "4\n",
                "the caller broke the promise requires n != 0 of positive"),
            ("oneline",
                "fn pick(a: Int, b: Int) -> Int\n    requires a>0 and " + Slashes + " a comment\n        b   >   0\n{\n    return a\n}\n\nfn main() {\n    print(\"{@pick(1, -1)}\")\n}\n",
                string.Empty,
                "the caller broke the promise requires a > 0 and b > 0 of pick"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => StopsAsync(row.Name, row.Source, row.Output, row.Stop, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(Smoke = true)]
    private static async Task Broken_ensures_identifies_the_function_and_exit(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("ensures",
                "fn half(n: Int) -> Int\n    ensures result * 2 == n\n{\n    @return n / 2\n}\n\nfn main() {\n    print(\"{half(8)}\")\n    print(\"{half(7)}\")\n}\n",
                "4\n",
                "half broke its promise ensures result * 2 == n"),
            ("oldfield",
                "record Counter {\n    count: Int\n\n    mut fn add(n: Int)\n        ensures count == old(count) + n\n    {\n        if n > 100 {\n            count += 100\n            @return\n        }\n        count += n\n    }\n}\n\n"
                + "fn main() {\n    var c = Counter(count: 0)\n    mut c.add(5)\n    print(\"{c.count}\")\n    mut c.add(500)\n}\n",
                "5\n",
                "Counter.add broke its promise ensures count == old(count) + n"),
            ("end",
                "fn grow(mut n: Int)\n    ensures n > old(n)\n{\n    n = n * 2\n@}\n\nfn main() {\n    var a = 3\n    grow(mut a)\n    print(\"{a}\")\n    var b = 0\n    grow(mut b)\n}\n",
                "6\n",
                "grow broke its promise ensures n > old(n)"),
            ("mark",
                "fn find(name: Text) -> Int? {\n    return None\n}\n\n"
                + "fn found(name: Text) -> Int?\n    ensures result != None\n{\n    let n = find(name)@?\n    return Some(n)\n}\n\n"
                + "fn main() {\n    print(\"{found(\"tea\")}\")\n}\n",
                string.Empty,
                "found broke its promise ensures result != None"),
            ("mutparam",
                "fn decrease(mut n: Int)\n    ensures n < old(n)\n{\n    if n > 10 {\n        n -= 1\n    }\n@}\n\nfn main() {\n    var x = 20\n    decrease(mut x)\n    print(\"{x}\")\n    var y = 5\n    decrease(mut y)\n}\n",
                "19\n",
                "decrease broke its promise ensures n < old(n)"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => StopsAsync(row.Name, row.Source, row.Output, row.Stop, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task A_broken_requires_fails_a_test_with_the_stop_message(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(Withdraw + "test \"too much\" {\n    assert withdraw(1, 2) == 0\n}\n", "f14test.agni");
        using var output = new StringWriter();
        CoreRunResult result = await CoreInterpreter.RunTestAsync(program, "too much", output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, result.Outcome, "outcome");
        Check.Equal("Agni stopped the program: the caller broke the promise requires amount <= balance of withdraw at f14test.agni:10:12\n", result.StopMessage, "message");
    }
}
