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
    private static async Task Bounded_verification_reports_failures_reachable_within_the_bound(CancellationToken cancellationToken)
    {
        const string NotSix = "fn not_six(n: Int) -> Int\n    requires n >= 0\n    ensures result != 6\n{\n    if n == 0 {\n        return 0\n    }\n    return n + not_six(n - 1)\n}\n";
        const string GrowAssert = "fn grow_assert(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var t = 0\n    var left = n\n    while left > 0 {\n        left -= 1\n        t += 1\n        assert t != 6\n    }\n    return t\n}\n";
        const string WrongProduct = "fn wrong_product(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 2 and a > 0 and n >= 0 and n <= 10\n    ensures result == n\n{\n    var t = 0\n    var i = 0\n    while i < n {\n        t = t + a\n        i += 1\n    }\n    return t\n}\n\n"
            + "fn wrong_product_assert(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 2 and a > 0 and n >= 0 and n <= 10\n{\n    var t = 0\n    var i = 0\n    while i < n {\n        t = t + a\n        i += 1\n        assert t == i\n    }\n    return t\n}\n";
        (string Label, string Source, int? Bound, Action<VerificationReport> CheckReport)[] rows =
        [
            ("loop without a bound", PlusThree, null, static report =>
                Check.True(!ProvedKit.Promise(report, "plus_three", "ensures result != 7").IsBroken, "without the bound the bug is not found")),
            ("loop failure with replay", PlusThree, 8, static report =>
            {
                PromiseVerdict verdict = IsBroken(report, "plus_three", "ensures result != 7", "x = 4");
                Check.Equal("Agni stopped the program: plus_three broke its promise ensures result != 7 at f23.agni:9:5", verdict.Counterexample!.Stop, "the stop seen when it was run");
                Check.Contains("found while following loops and recursive calls up to 8 times", verdict.Reason);
            }),
            ("recursive failure", NotSix, 5, static report => IsBroken(report, "not_six", "ensures result != 6", "n = 3")),
            ("failure beyond the smaller bound", Grow, 3, static report => IsBounded(report, "grow", "ensures result != 6", 3)),
            ("failure within the larger bound", Grow, 8, static report => IsBroken(report, "grow", "ensures result != 6", "n = 6")),
            ("assert failure beyond the smaller bound", GrowAssert, 3, static report => AssertIsBounded(report, "grow_assert", "t != 6", 3)),
            ("assert failure within the larger bound", GrowAssert, 8, static report =>
            {
                AssertVerdict broken = AssertOf(report, "grow_assert", "t != 6");
                Check.True(broken.IsBroken && !broken.IsBounded, "the assert is Broken within bound 8: " + Describe(broken));
                Check.Equal("n = 6", broken.Counterexample!.Shown, "failing input");
                Check.Contains("found while following loops and recursive calls up to 8 times", broken.Reason);
            }),
            ("a callee whose loop always finishes lets the caller's promise be Proved",
                "type Steps = Int where value >= 0 and value <= 4\n\nchoice Plan {\n    Idle\n    Repeat(times: Steps)\n}\n\n"
                + "fn run_plan(p: Plan) -> Int\n    ensures result >= 0 and result <= 4\n{\n    return match p {\n        Idle => 0\n        Repeat(t) => loop_count(t)\n    }\n}\n\n"
                + "fn loop_count(t: Steps) -> Int\n    ensures result == t\n{\n    var k = 0\n    while k < t {\n        k += 1\n    }\n    return k\n}\n",
                8, static report => ProvedKit.IsProved(report, "run_plan", "ensures result >= 0 and result <= 4")),
            ("a callee that invokes a function value cannot establish termination",
                "fn forever(n: Int) -> Int { return forever(n) }\n\nfn apply(job: fn() -> Int) -> Int { return job() }\n\n"
                + "fn checked(job: fn() -> Int) -> Int\n    ensures result == 0\n{\n    let ignored = apply(job)\n    return 0\n}\n\n"
                + "fn main() {\n    print(\"{checked(fn() -> Int { forever(0) })}\")\n}\n",
                8, static report => NotBounded(report, "checked", "ensures result == 0")),
            ("a direct function-value call with a bounded-loop callee cannot establish termination",
                "fn forever(n: Int) -> Int { return forever(n) }\n\ntype Steps = Int where value >= 0 and value <= 4\n\n"
                + "fn count_up(t: Steps) -> Int {\n    var k = 0\n    while k < t {\n        k += 1\n    }\n    return k\n}\n\n"
                + "fn checked(job: fn() -> Int) -> Int\n    ensures result == 0\n{\n    let steps = count_up(2)\n    let ignored = job()\n    return 0\n}\n\n"
                + "fn main() {\n    print(\"{checked(fn() -> Int { forever(0) })}\")\n}\n",
                8, static report =>
                {
                    NotBounded(report, "checked", "ensures result == 0");
                    Check.Contains("calls a function value", ProvedKit.Promise(report, "checked", "ensures result == 0").Reason);
                }),
            ("a direct function-value call without a loop stays not sure",
                "fn forever(n: Int) -> Int { return forever(n) }\n\n"
                + "fn checked(job: fn() -> Int) -> Int\n    ensures result == 0\n{\n    let ignored = job()\n    return 0\n}\n\n"
                + "fn main() {\n    print(\"{checked(fn() -> Int { forever(0) })}\")\n}\n",
                8, static report =>
                {
                    NotBounded(report, "checked", "ensures result == 0");
                    Check.Contains("calls a function value", ProvedKit.Promise(report, "checked", "ensures result == 0").Reason);
                }),
            ("false product claim within bound is Broken and never Bounded", WrongProduct, 3, static report =>
            {
                AssertVerdict assertVerdict = AssertOf(report, "wrong_product_assert", "t == i");
                PromiseVerdict promiseVerdict = ProvedKit.Promise(report, "wrong_product", "ensures result == n");
                Check.True(assertVerdict.IsBroken && !assertVerdict.IsBounded && !assertVerdict.Proved, "t == i fails when a = 2: " + Describe(assertVerdict));
                Check.True(promiseVerdict.IsBroken && !promiseVerdict.IsBounded && !promiseVerdict.Proved, "ensures result == n is Broken, never Bounded or Proved, when a = 2, b = 1 breaks the run: " + Describe(promiseVerdict));
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = row.Bound is int bound
                    ? await VerifyAsync(row.Source, bound, cancellationToken).ConfigureAwait(false)
                    : await PlainAsync(row.Source, cancellationToken).ConfigureAwait(false);
                row.CheckReport(report);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
