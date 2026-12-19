using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Bounded.BoundedKit;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Bounded;

internal static class BrokenWithinBoundTests
{
    private const string PlusThree = "fn plus_three(x: Int) -> Int\n    requires x >= 0 and x <= 100\n    ensures result != 7\n{\n    var t = x\n    for i in 0..3 {\n        t = t + 1\n    }\n    return t\n}\n";

    private const string Grow = "fn grow(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result != 6\n{\n    var t = 0\n    var left = n\n    while left > 0 {\n        left -= 1\n        t += 1\n    }\n    return t\n}\n";

    [Test(Smoke = true)]
    private static async Task A_bug_inside_the_bound_is_Broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport plain = await PlainAsync(PlusThree, cancellationToken).ConfigureAwait(false);
        Check.True(!ProvedKit.Promise(plain, "plus_three", "ensures result != 7").IsBroken, "without the bound the bug is not found");
        VerificationReport report = await VerifyAsync(PlusThree, 8, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "plus_three", "ensures result != 7", "x = 4");
        Check.Equal("Agni stopped the program: plus_three broke its promise ensures result != 7 at f23.agni:9:5", verdict.Counterexample!.Stop, "the stop seen when it was run");
        Check.Contains("found while following loops and recursive calls up to 8 times", verdict.Reason);
    }

    [Test]
    private static async Task A_bug_in_a_recursive_function_is_found_within_the_depth(CancellationToken cancellationToken)
    {
        const string Source = "fn not_six(n: Int) -> Int\n    requires n >= 0\n    ensures result != 6\n{\n    if n == 0 {\n        return 0\n    }\n    return n + not_six(n - 1)\n}\n";
        VerificationReport report = await VerifyAsync(Source, 5, cancellationToken).ConfigureAwait(false);
        IsBroken(report, "not_six", "ensures result != 6", "n = 3");
    }

    [Test]
    private static async Task A_bug_past_the_bound_is_not_reported_and_the_bound_is_stated(CancellationToken cancellationToken)
    {
        IsBounded(await VerifyAsync(Grow, 3, cancellationToken).ConfigureAwait(false), "grow", "ensures result != 6", 3);
        IsBroken(await VerifyAsync(Grow, 8, cancellationToken).ConfigureAwait(false), "grow", "ensures result != 6", "n = 6");
    }

    [Test]
    private static async Task An_overflow_inside_the_bound_is_Broken(CancellationToken cancellationToken)
    {
        const string Source = "fn tripled(x: Int) -> Int\n    requires x >= 0\n{\n    var t = x\n    for i in 0..2 {\n        t = t * 3\n    }\n    return t\n}\n";
        VerificationReport report = await VerifyAsync(Source, 4, cancellationToken).ConfigureAwait(false);
        OverflowVerdict broken = ProvedKit.Overflows(report, "tripled").Single(o => o.Operation.Operation == Core.CoreOperation.MultiplyInt);
        Check.True(broken.IsBroken, "t * 3 overflows for a large x: " + broken.Reason);
        Check.Contains("Agni stopped the program: whole-number overflow", broken.Counterexample!.Stop);
        Check.True(long.Parse(broken.Counterexample.Inputs[0].Text, System.Globalization.CultureInfo.InvariantCulture) > long.MaxValue / 9, "the input really is large enough to overflow");
    }

    [Test]
    private static async Task A_broken_requires_on_a_later_round_names_the_caller_inputs(CancellationToken cancellationToken)
    {
        const string Source = "fn small(x: Int) -> Int\n    requires x < 2\n{\n    return x\n}\n\nfn walk(n: Int) -> Int\n    requires n >= 0 and n <= 10\n{\n    var total = 0\n    var i = 0\n    while i < n {\n        total += small(i)\n        i += 1\n    }\n    return total\n}\n";
        VerificationReport report = await VerifyAsync(Source, 4, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "small", "requires x < 2", "n = 3");
        Check.Contains("the caller broke the promise requires x < 2 of small", verdict.Counterexample!.Stop);
    }

    [Test]
    private static async Task A_candidate_that_does_not_fail_when_run_is_never_Broken(CancellationToken cancellationToken)
    {
        const string Source = "fn halve(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result >= 0\n{\n    var left = n\n    while left > 1 {\n        left = left / 2\n    }\n    return left\n}\n";
        VerificationReport report = await VerifyAsync(Source, 8, cancellationToken).ConfigureAwait(false);
        NoneBroken(report);
    }
}
