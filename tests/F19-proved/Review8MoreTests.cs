using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class Review8MoreTests
{
    private const string Deep =
        "record Deep {\n    a: Box1\n}\n\nrecord Box1 {\n    b: Box2\n}\n\nrecord Box2 {\n    c: Box3\n}\n\n"
        + "record Box3 {\n    d: Box4\n}\n\nrecord Box4 {\n    v: Float\n}\n\n";

    [Test(FullGate = true)]
    private static Task Promise_arithmetic_safety_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("ensures overflow", A_promise_whose_own_arithmetic_can_overflow_is_not_proved),
                ("division by zero", A_promise_that_can_divide_by_zero_is_not_proved),
                ("requires overflow", A_requires_whose_own_arithmetic_can_overflow_at_a_call_is_not_proved),
                ("runtime overflow", A_promise_whose_arithmetic_overflows_stops_the_program_as_the_verdict_warns),
            ],
            cancellationToken);

    private static async Task A_promise_whose_own_arithmetic_can_overflow_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn top(x: Int) -> Int\n    ensures result + 1 > x\n{\n    return x\n}\n\n"
            + "fn safe(x: Int) -> Int\n    requires x < 100\n    ensures result + 1 > x\n{\n    return x\n}\n",
            cancellationToken);
        NotSure(report, "top", "ensures result + 1 > x", "the promise's own arithmetic may overflow or divide by zero");
        IsProved(report, "safe", "ensures result + 1 > x");
    }

    private static async Task A_promise_that_can_divide_by_zero_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn ratio(n: Int, d: Int) -> Int\n    ensures result == 0 or n / d != 0\n{\n    return 1\n}\n\n"
            + "fn exact(n: Int, d: Int) -> Int\n    requires d > 0\n    ensures result == n / d\n{\n    return n / d\n}\n",
            cancellationToken);
        NotSure(report, "ratio", "ensures result == 0 or n / d != 0", "the promise's own arithmetic may overflow or divide by zero");
        IsProved(report, "exact", "ensures result == n / d");
    }

    private static async Task A_requires_whose_own_arithmetic_can_overflow_at_a_call_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn g(x: Int) -> Int\n    requires x + 1 > 0\n{\n    return x\n}\n\n"
            + "fn f(a: Int) -> Int\n    requires a >= 0\n{\n    return g(a)\n}\n",
            cancellationToken);
        NotSure(report, "g", "requires x + 1 > 0", "the promise's own arithmetic may overflow or divide by zero");
    }

    private static async Task A_promise_whose_arithmetic_overflows_stops_the_program_as_the_verdict_warns(CancellationToken cancellationToken)
    {
        string source = "fn top(x: Int) -> Int\n    ensures result + 1 > x\n{\n    return x\n}\n\n"
            + "fn main() {\n    print(\"{top(9_223_372_036_854_775_807)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r8promise",
            source,
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at r8promise.agni:2:20",
            cancellationToken).ConfigureAwait(false);
    }

    [Test(FullGate = true)]
    private static Task Callee_termination_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("looping callee", A_caller_of_a_function_with_a_loop_is_not_proved),
                ("proved callees", A_caller_of_functions_proved_to_finish_is_proved),
                ("recursive and dynamic callees", A_caller_of_a_recursive_function_or_one_reached_through_a_value_is_not_proved),
                ("inline recursion", A_function_that_calls_itself_through_an_inline_function_may_not_finish),
            ],
            cancellationToken);

    private static async Task A_caller_of_a_function_with_a_loop_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn spin(n: Int) -> Int\n    ensures result == 0\n{\n    var k = n\n    while k != 0 {\n        k = k - 1\n    }\n    return 0\n}\n\n"
            + "fn uses(n: Int) -> Int\n    ensures result == 0\n{\n    return spin(n)\n}\n\n"
            + "fn deeper(n: Int) -> Int\n    ensures result == 0\n{\n    return uses(n)\n}\n\n"
            + "fn plain(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\n"
            + "fn calls_plain(n: Int) -> Int\n    ensures result == n\n{\n    return plain(n)\n}\n",
            cancellationToken);
        NotSure(report, "uses", "ensures result == 0", "calls a function that may not finish (spin)");
        NotSure(report, "deeper", "ensures result == 0", "calls a function that may not finish (spin)");
        IsProved(report, "calls_plain", "ensures result == n");
    }

    private static async Task A_caller_of_functions_proved_to_finish_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n\n"
            + "fn down(n: Int) -> Int\n    requires n >= 0\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n\n"
            + "fn steps(n: Int) -> Int {\n    var t = 0\n    for i in 0..3 {\n        t = i\n    }\n    return t\n}\n\n"
            + "fn uses(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == 5\n{\n    let a = count(n)\n    let b = down(n)\n    let c = steps(n)\n    return 5\n}\n\n"
            + "fn spin(n: Int) -> Int {\n    var k = n\n    while k != 0 {\n        k = k - 1\n    }\n    return 0\n}\n\n"
            + "fn uses_spin(n: Int) -> Int\n    ensures result == 5\n{\n    let a = spin(n)\n    return 5\n}\n",
            cancellationToken);
        IsProved(report, "uses", "ensures result == 5");
        NotSure(report, "uses_spin", "ensures result == 5", "calls a function that may not finish (spin)");
    }

    private static async Task A_caller_of_a_recursive_function_or_one_reached_through_a_value_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn down(n: Int) -> Int\n    ensures result == 0\n{\n    if n <= 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n\n"
            + "fn direct(n: Int) -> Int\n    ensures result == 0\n{\n    return down(n)\n}\n\n"
            + "fn by_value(n: Int) -> Int\n    ensures result == 7\n{\n    let g = down\n    let y = g(n)\n    return 7\n}\n",
            cancellationToken);
        NotSure(report, "direct", "ensures result == 0", "calls a function that may not finish (down)");
        NotSure(report, "by_value", "ensures result == 7", "calls a function that may not finish (down)");
    }

    private static async Task A_function_that_calls_itself_through_an_inline_function_may_not_finish(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn spin(n: Int) -> Int\n    ensures result == 1\n{\n    let g = fn(x: Int) -> Int { return spin(x) }\n    let y = g(n)\n    return 1\n}\n",
            cancellationToken);
        NotSure(report, "spin", "ensures result == 1", "decreases");
    }

    [Test(FullGate = true)]
    private static async Task A_float_nested_deeper_than_the_prover_follows_is_not_proved_equal_to_itself(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            Deep + "fn deep_same(x: Deep) -> Bool\n    ensures result\n{\n    return x == x\n}\n\n"
            + "choice Maybe {\n    Nil\n    Has(v: Float)\n}\n\n"
            + "fn maybe_same(m: Maybe) -> Bool\n    ensures result\n{\n    return m == m\n}\n\n"
            + "fn nested(xs: List<List<Float>>) -> Bool\n    ensures result\n{\n    return xs == xs\n}\n\n"
            + "fn texts(xs: List<Text>) -> Bool\n    ensures result\n{\n    return xs == xs\n}\n",
            cancellationToken);
        NotSure(report, "deep_same", "ensures result", string.Empty);
        NotSure(report, "maybe_same", "ensures result", string.Empty);
        NotSure(report, "nested", "ensures result", string.Empty);
        IsProved(report, "texts", "ensures result");
    }

    [Test(FullGate = true)]
    private static async Task A_mut_call_in_an_if_condition_changes_the_local_before_both_branches(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn tick(mut k: Int) -> Bool\n    ensures result\n{\n    k = 9_223_372_036_854_775_807\n    return true\n}\n\n"
            + "fn after(n: Int) -> Int {\n    var k = 0\n    if tick(mut k) {\n        return k + 1\n    }\n    return n\n}\n",
            cancellationToken);
        Check.True(!Overflows(report, "after").Single().Proved, "k + 1 is not proved: tick set k to the largest number");
    }
}
