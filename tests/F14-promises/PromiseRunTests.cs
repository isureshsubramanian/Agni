using Agni.TestRunner;
using static Agni.Tests.Promises.PromiseKit;

namespace Agni.Tests.Promises;

internal static class PromiseRunTests
{
    [Test(Smoke = true)]
    private static async Task Kept_promises_let_the_bank_sample_run_the_same_both_ways(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("bank", cancellationToken).ConfigureAwait(false);
        await RunsAsync("bank", source, "ana has 120\n750\n0 5 10\nvisits 2\n", cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task A_promise_may_call_a_function_without_side_effects(CancellationToken cancellationToken) =>
        RunsAsync(
            "pure",
            "fn is_even(n: Int) -> Bool {\n    var rest = n % 2\n    return rest == 0\n}\n\n"
            + "fn half(n: Int) -> Int\n    requires is_even(n)\n    ensures result * 2 == n\n{\n    return n / 2\n}\n\n"
            + "fn main() {\n    print(\"{half(10)} {half(-4)}\")\n}\n",
            "5 -2\n",
            cancellationToken);

    [Test]
    private static Task A_recursive_function_keeps_its_promises_on_every_call(CancellationToken cancellationToken) =>
        RunsAsync(
            "factorial",
            "fn factorial(n: Int) -> Int\n    requires n >= 0 and n <= 20\n    ensures result >= 1\n{\n    if n == 0 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\n"
            + "fn main() {\n    print(\"{factorial(5)} {factorial(20)}\")\n}\n",
            "120 2432902008176640000\n",
            cancellationToken);

    [Test]
    private static Task Ensures_is_checked_at_every_return_including_inside_loops(CancellationToken cancellationToken) =>
        RunsAsync(
            "loops",
            "fn first_multiple(of: Int, from: Int) -> Int\n    requires of > 0\n    ensures result % of == 0 and result >= from\n{\n"
            + "    var n = from\n    while true {\n        if n % of == 0 {\n            return n\n        }\n        n += 1\n    }\n    return 0\n}\n\n"
            + "fn main() {\n    print(\"{first_multiple(7, 20)} {first_multiple(5, 5)}\")\n}\n",
            "21 5\n",
            cancellationToken);

    [Test]
    private static Task Ensures_on_a_function_that_gives_nothing_is_checked_at_its_end(CancellationToken cancellationToken) =>
        RunsAsync(
            "nothing",
            "fn double_it(mut n: Int)\n    ensures n == old(n) * 2\n{\n    if n == 0 {\n        return\n    }\n    n *= 2\n}\n\n"
            + "fn main() {\n    var a = 0\n    var b = 21\n    double_it(mut a)\n    double_it(mut b)\n    print(\"{a} {b}\")\n}\n",
            "0 42\n",
            cancellationToken);

    [Test]
    private static Task Old_is_the_value_at_the_call_even_after_the_body_changed_it(CancellationToken cancellationToken) =>
        RunsAsync(
            "old",
            "record Stock {\n    items: Int\n    sold: Int\n\n    mut fn sell(n: Int)\n        requires n > 0 and n <= items\n"
            + "        ensures items == old(items) - n\n        ensures sold == old(sold) + n\n        ensures items + sold == old(items + sold)\n    {\n"
            + "        items -= n\n        sold += n\n    }\n}\n\n"
            + "fn main() {\n    var stock = Stock(items: 10, sold: 0)\n    mut stock.sell(3)\n    mut stock.sell(7)\n    print(\"{stock}\")\n}\n",
            "Stock(items: 0, sold: 10)\n",
            cancellationToken);

    [Test]
    private static Task Ensures_is_checked_when_a_question_mark_gives_back_early(CancellationToken cancellationToken) =>
        RunsAsync(
            "early",
            "fn find(name: Text) -> Int? {\n    if name == \"tea\" {\n        return Some(3)\n    }\n    return None\n}\n\n"
            + "fn doubled(name: Text) -> Int?\n    ensures match result {\n        Some(n) => n % 2 == 0\n        None => name != \"tea\"\n    }\n{\n"
            + "    let n = find(name)?\n    return Some(n * 2)\n}\n\n"
            + "fn main() {\n    print(\"{doubled(\"tea\")} {doubled(\"milk\")}\")\n}\n",
            "Some(6) None\n",
            cancellationToken);

    [Test]
    private static Task Arguments_are_worked_out_once_before_the_requires_check(CancellationToken cancellationToken) =>
        RunsAsync(
            "once",
            Withdraw
            + "fn given(n: Int) -> Int {\n    print(\"given {n}\")\n    return n\n}\n\n"
            + "fn main() {\n    print(\"{withdraw(given(100), given(30))}\")\n}\n",
            "given 100\ngiven 30\n70\n",
            cancellationToken);

    [Test]
    private static Task A_promise_may_use_an_if_value_with_its_own_lets(CancellationToken cancellationToken) =>
        RunsAsync(
            "blocks",
            "fn sign(n: Int) -> Int\n    ensures if n < 0 {\n        let minus = -1\n        result == minus\n    } else {\n        result >= 0\n    }\n{\n"
            + "    if n < 0 {\n        return -1\n    }\n    return if n == 0 { 0 } else { 1 }\n}\n\n"
            + "fn main() {\n    print(\"{sign(-9)} {sign(0)} {sign(4)}\")\n}\n",
            "-1 0 1\n",
            cancellationToken);

    [Test]
    private static Task A_requires_inside_a_promise_is_checked_too(CancellationToken cancellationToken) =>
        RunsAsync(
            "nested",
            "fn root(n: Int) -> Int\n    requires n >= 0\n{\n    var r = 0\n    while (r + 1) * (r + 1) <= n {\n        r += 1\n    }\n    return r\n}\n\n"
            + "fn floor_root(n: Int) -> Int\n    requires n >= 0\n    ensures result == root(n)\n{\n    return root(n)\n}\n\n"
            + "fn main() {\n    print(\"{floor_root(17)} {floor_root(0)}\")\n}\n",
            "4 0\n",
            cancellationToken);

    [Test]
    private static Task Promises_work_on_a_records_own_function_that_gives_a_value(CancellationToken cancellationToken) =>
        RunsAsync(
            "member",
            "record Box {\n    width: Int\n    height: Int\n\n    fn area() -> Int\n        requires width >= 0 and height >= 0\n        ensures result >= width and result >= height or result == 0\n    {\n        return width * height\n    }\n}\n\n"
            + "fn main() {\n    let box = Box(width: 3, height: 4)\n    print(\"{box.area()} {Box(width: 0, height: 9).area()}\")\n}\n",
            "12 0\n",
            cancellationToken);

    [Test]
    private static Task Tests_in_the_language_call_functions_with_promises(CancellationToken cancellationToken) =>
        RunsAsync(
            "tests",
            Withdraw + "fn main() {\n    print(\"{withdraw(5, 5)}\")\n}\n\ntest \"withdraw keeps its promises\" {\n    assert withdraw(10, 4) == 6\n}\n",
            "0\n",
            cancellationToken);
}
