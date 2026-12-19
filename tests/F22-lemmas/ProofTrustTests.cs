using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class ProofTrustTests
{
    private const string InvariantFromWrongCalc =
        "fn t(a: Int) -> Int {\n    var w = 0\n    var i = 0\n    while i < 1\n        invariant w == 0\n        invariant i >= 0\n        decreases 1 - i\n    {\n        w += a\n        calc { i == 5 }\n        i += 1\n    }\n    return w * w\n}\n";

    private const string TrustedEnsures =
        "fn h(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\n"
        + "lemma ok(n: Int)\n    requires n > 0\n    ensures h(n) > 0\n{\n}\n\n"
        + "fn t(x: Int) -> Int\n    requires x > 0 and x < 1000\n{\n    ok(x)\n    return 100 / x\n}\n";

    private const string GuardedEnsures =
        "fn h(n: Int) -> Int\n    ensures result > 100\n{\n    assert n > 100\n    return n\n}\n\n"
        + "lemma big(n: Int)\n    ensures n > 100\n{\n    let y = h(n)\n}\n";

    private const string RuleKeptAtCall =
        "type Pos = Int where value > 0\n\n"
        + "lemma l(q: Pos)\n    ensures q > 0\n{\n}\n\n"
        + "fn t(x: Int) -> Int\n    requires x > 5 and x < 1000\n{\n    l(x - 5)\n    return 100 / (x - 5)\n}\n";

    private static OverflowVerdict Operation(VerificationReport report, string function, CoreOperation operation) =>
        report.Overflows.LastOrDefault(o => string.Equals(o.Function, function, StringComparison.Ordinal) && o.Operation.Operation == operation)
        ?? throw new CheckFailedException($"no {operation} in {function}");

    [Test]
    private static async Task An_invariant_kept_only_by_a_wrong_calc_step_does_not_prove_a_product_after_the_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(InvariantFromWrongCalc, cancellationToken);
        Check.True(!Operation(report, "t", CoreOperation.MultiplyInt).Proved, "w * w overflows for a = 3037000500; w == 0 holds only because of the wrong calc step");
    }

    [Test]
    private static async Task A_lemma_may_use_the_ensures_of_a_function_whose_promises_and_checks_are_all_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(TrustedEnsures, cancellationToken);
        IsProved(report, "ok", "ensures h(n) > 0");
        Check.True(Step(report, "t", "lemma call ok(x)").Proved, "the lemma call is Proved");
        Check.True(Operation(report, "t", CoreOperation.DivideInt).Proved, "100 / x is Proved from requires x > 0");
    }

    [Test]
    private static async Task A_lemma_does_not_use_an_ensures_that_holds_only_because_of_an_assert(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(GuardedEnsures, cancellationToken);
        Check.True(!Promise(report, "big", "ensures n > 100").Proved, "the ensures of h leans on its assert, which is only checked as the program runs");
    }

    [Test]
    private static async Task A_lemma_call_whose_argument_keeps_the_range_rule_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(RuleKeptAtCall, cancellationToken);
        Check.True(Step(report, "t", "lemma call l(x - 5)").Proved, "x - 5 > 0 follows from requires x > 5");
        Check.True(Operation(report, "t", CoreOperation.DivideInt).Proved, "100 / (x - 5) is Proved");
    }
}
