using Agni.Obligations;
using Agni.Tests.Bounded;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class Review15FoundTests
{
    private const string Callees =
        "fn zero(mut k: Int) -> Int\n    ensures k == 0\n    ensures result == 1\n{\n    k = 0\n    return 1\n}\n\n"
        + "fn big(mut k: Int) -> Int\n    ensures k == 9_223_372_036_854_775_807\n    ensures result == 0\n{\n    k = 9_223_372_036_854_775_807\n    return 0\n}\n\n"
        + "fn get_then_inc(mut k: Int) -> Int\n    requires k > -1000000 and k < 1000000\n    ensures result == old(k)\n    ensures k == old(k) + 1\n{\n    let r = k\n    k = k + 1\n    return r\n}\n\n"
        + "fn add(a: Int, b: Int) -> Int\n    requires a > -10000000 and a < 10000000 and b > -10000000 and b < 10000000\n    ensures result == a + b\n{\n    return a + b\n}\n\n";

    private const string Divide =
        "fn hundred_over(x: Int) -> Int {\n    var d = 1\n    let r = zero(mut d)\n    return 100 / d\n}\n\n";

    private const string Wrap =
        "fn next(x: Int) -> Int {\n    var v = 0\n    let r = big(mut v)\n    return v + 1\n}\n\n";

    private const string Kept =
        "fn same(x: Int) -> Int\n    ensures result == x\n{\n    var y = x\n    let r = zero(mut y)\n    return y\n}\n\n"
        + "fn wrong_nested(x: Int) -> Int\n    requires x > 0 and x < 100\n    ensures result == 2 * x\n{\n    var y = x\n    let r = get_then_inc(mut y)\n    return r + y\n}\n\n"
        + "fn wrong_argument(x: Int) -> Int\n    requires x > 0 and x < 100\n    ensures result == 2 * x\n{\n    var y = x\n    return add(get_then_inc(mut y), y)\n}\n\n"
        + "fn wrong_assigned(x: Int) -> Int\n    requires x > 0 and x < 100\n    ensures result == x\n{\n    var y = x\n    var t = 0\n    t = get_then_inc(mut y)\n    return y\n}\n\n";

    private const string Hinted =
        "fn reset_loop(n: Int) -> Int\n    requires n >= 1 and n <= 3\n    ensures result == 5\n{\n    var k = 5\n    for i in 0..n {\n        let r = zero(mut k)\n    }\n    return k\n}\n\n"
        + "fn hint_div(n: Int) -> Int\n    requires n >= 1 and n <= 3\n{\n    var k = 5\n    for i in 0..n {\n        let r = zero(mut k)\n    }\n    return 100 / k\n}\n\n";

    private static string StopAt(string source, string file, string marker)
    {
        string where = Position(source, marker);
        string[] parts = where.Replace("line ", string.Empty, StringComparison.Ordinal).Split(", column ");
        return file + ".agni:" + parts[0] + ":" + parts[1];
    }

    [Test(FullGate = true)]
    private static Task Kept_mut_call_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("local change", A_mut_change_inside_a_call_whose_result_is_kept_reaches_the_prover),
                ("divisor zeroed", A_division_by_a_local_zeroed_through_a_kept_mut_call_is_not_proved),
                ("compiled division", A_kept_mut_call_does_not_make_the_compiled_division_crash),
                ("compiled addition", A_kept_mut_call_does_not_make_the_compiled_addition_wrap),
                ("loop range hint", A_range_hint_is_not_kept_through_a_kept_mut_call_in_the_loop),
                ("bounded verification", Bounded_mode_does_not_prove_a_promise_broken_by_a_kept_mut_call),
            ],
            cancellationToken);

    private static async Task A_mut_change_inside_a_call_whose_result_is_kept_reaches_the_prover(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Callees + Kept, cancellationToken);
        NotSure(report, "same", "ensures result == x", string.Empty);
        NotSure(report, "wrong_nested", "ensures result == 2 * x", string.Empty);
        NotSure(report, "wrong_argument", "ensures result == 2 * x", string.Empty);
        NotSure(report, "wrong_assigned", "ensures result == x", string.Empty);
    }

    private static async Task A_division_by_a_local_zeroed_through_a_kept_mut_call_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Callees + Divide + Wrap, cancellationToken);
        IReadOnlyList<OverflowVerdict> divide = Overflows(report, "hundred_over");
        Check.Equal(1, divide.Count, "one division in hundred_over");
        Check.True(!divide[0].Proved, "100 / d is not proved: zero(mut d) set d to 0 before the division");
        IReadOnlyList<OverflowVerdict> wrap = Overflows(report, "next");
        Check.Equal(1, wrap.Count, "one addition in next");
        Check.True(!wrap[0].Proved, "v + 1 is not proved: big(mut v) set v to Int.max before the addition");
    }

    private static async Task A_kept_mut_call_does_not_make_the_compiled_division_crash(CancellationToken cancellationToken)
    {
        string source = Callees + Divide + "fn main() {\n    print(\"{hundred_over(1)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r15divide",
            source,
            string.Empty,
            70,
            "Agni stopped the program: division by zero in 100 / 0 at " + StopAt(source, "r15divide", "/ d"),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task A_kept_mut_call_does_not_make_the_compiled_addition_wrap(CancellationToken cancellationToken)
    {
        string source = Callees + Wrap + "fn main() {\n    print(\"{next(1)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r15wrap",
            source,
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at " + StopAt(source, "r15wrap", "+ 1\n}"),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task A_range_hint_is_not_kept_through_a_kept_mut_call_in_the_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Callees + Hinted, cancellationToken);
        NotSure(report, "reset_loop", "ensures result == 5", string.Empty);
        List<OverflowVerdict> divide = Overflows(report, "hint_div").Where(static o => o.Operation.Operation == Agni.Core.CoreOperation.DivideInt).ToList();
        Check.Equal(1, divide.Count, "one division in hint_div");
        Check.True(!divide[0].Proved, "100 / k is not proved: the loop set k to 0");
    }

    private static async Task Bounded_mode_does_not_prove_a_promise_broken_by_a_kept_mut_call(CancellationToken cancellationToken)
    {
        VerificationReport report = await BoundedKit.VerifyAsync(Callees + Hinted, 4, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = Promise(report, "reset_loop", "ensures result == 5");
        Check.True(!verdict.Proved && !verdict.IsBounded, "reset_loop returns 0 for every n from 1 to 3, so --bounded 4 must not call it Proved or Bounded; it is " + BoundedKit.Describe(verdict));
    }
}
