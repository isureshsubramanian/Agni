using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class NotSureTests
{
    [Test(Smoke = true)]
    private static async Task A_wrong_promise_is_never_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn less(amount: Int) -> Int\n    requires amount > 0 and amount < 100\n    ensures result > amount\n    ensures result >= 0\n{\n    return amount - 1\n}\n",
            cancellationToken);
        NotSure(report, "less", "ensures result > amount", "the prover found a case it could not rule out");
        IsProved(report, "less", "ensures result >= 0");
    }

    [Test]
    private static async Task Multiplying_two_values_without_known_limits_waits_for_F24(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn area(w: Int, h: Int) -> Int\n    requires w >= 0 and h >= 0\n    ensures result >= 0\n{\n    return w * h\n}\n",
            cancellationToken);
        IsProved(report, "area", "ensures result >= 0");
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "area");
        Check.Equal(1, overflows.Count, "one multiplication");
        Check.True(!overflows[0].Proved, "w * h is not proved to fit");
        Check.Contains("non-linear arithmetic, which Agni cannot prove yet", overflows[0].Reason);
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Addition_of_two_unbounded_numbers_may_overflow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n", cancellationToken);
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "add");
        Check.Equal(1, overflows.Count, "one addition");
        Check.True(!overflows[0].Proved, "a + b may overflow");
        Check.Equal(0, report.ProvedSafe.Count, "no check is left out");
    }

    [Test]
    private static async Task A_value_changed_in_a_loop_waits_for_invariants(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var left = n\n    var i = 0\n    while left > 0 {\n        left -= 1\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        NotSure(report, "count", "ensures result == n", "a loop that has no invariant line");
    }

    [Test]
    private static async Task A_promise_of_a_function_with_a_loop_waits_for_decreases(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn wait(n: Int) -> Int\n    ensures result == 0\n{\n    var i = n\n    while i > 0 {\n        i -= 1\n    }\n    return 0\n}\n",
            cancellationToken);
        NotSure(report, "wait", "ensures result == 0", "that it always finishes is not proved");
    }

    [Test]
    private static async Task A_function_that_calls_itself_waits_for_decreases(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn forever(n: Int) -> Int\n    ensures result == 1\n{\n    return forever(n)\n}\n\nfn factorial(n: Int) -> Int\n    requires n >= 0 and n <= 20\n    ensures result >= 1\n{\n    if n == 0 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n",
            cancellationToken);
        NotSure(report, "forever", "ensures result == 1", "it calls itself and has no decreases line");
        NotSure(report, "factorial", "ensures result >= 1", "it calls itself and has no decreases line");
    }

    [Test]
    private static async Task Decimals_and_text_wait_for_F25(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn half(x: Float) -> Float\n    ensures result == x / 2.0\n{\n    return x / 2.0\n}\n\nfn hello(name: Text) -> Text\n    ensures result != name\n{\n    return \"hello {name}\"\n}\n",
            cancellationToken);
        NotSure(report, "half", "ensures result == x / 2.0", "decimals or text, which Agni cannot prove yet");
        NotSure(report, "hello", "ensures result != name", "decimals or text, which Agni cannot prove yet");
    }

    [Test]
    private static async Task A_simple_bit_mask_promise_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn low(x: Int) -> Int\n    ensures result >= 0\n{\n    return x & 255\n}\n", cancellationToken);
        Check.True(Promise(report, "low", "ensures result >= 0").Proved, "x & 255 is never negative");
    }

    [Test]
    private static async Task Maps_are_not_followed_yet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn size(m: Map<Text, Int>) -> Int\n    ensures result >= 0\n{\n    return m.length\n}\n", cancellationToken);
        NotSure(report, "size", "ensures result >= 0", "it depends on maps");
    }

    [Test]
    private static async Task Fields_of_records_in_a_list_name_their_own_reason(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "record Item {\n    name: Text\n    quantity: Int\n}\n\nfn first(items: List<Item>) -> Int\n    requires items.length > 0\n    ensures result >= 0\n{\n    return items[0].quantity\n}\n",
            cancellationToken);
        NotSure(report, "first", "ensures result >= 0", "it depends on fields of records inside a list or set");
        Check.True(!report.Promises.Single(static p => p.Function == "first" && p.Promise.Text == "ensures result >= 0").Reason.Contains("maps", StringComparison.Ordinal), "no map is named");
    }

    [Test]
    private static async Task A_dotnet_result_is_never_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "foreign \"System.Math\" {\n    fn Abs(number: Int) -> Int\n}\n\nfn size(x: Int) -> Int\n    requires x > -100 and x < 100\n    ensures result >= 0\n{\n    return Abs(x)\n}\n",
            cancellationToken);
        NotSure(report, "size", "ensures result >= 0", "no promise of .NET is trusted");
    }

    [Test]
    private static async Task A_requires_with_no_call_in_the_file_is_not_judged(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify("fn pay(n: Int) -> Int\n    requires n > 0\n{\n    return n\n}\n", cancellationToken);
        NotSure(report, "pay", "requires n > 0", "nothing in this file calls");
    }

    [Test]
    private static async Task A_result_from_a_function_value_names_the_function_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn apply_once(f: fn(Int) -> Int, x: Int) -> Int\n    ensures result >= 0\n{\n    return f(x)\n}\n",
            cancellationToken);
        NotSure(report, "apply_once", "ensures result >= 0", "a call through a function value returns");
        PromiseVerdict verdict = Promise(report, "apply_once", "ensures result >= 0");
        Check.True(!verdict.Reason.Contains("decimals or text", StringComparison.Ordinal), "the reason is not about decimals or text:\n" + verdict.Reason);
    }
}
