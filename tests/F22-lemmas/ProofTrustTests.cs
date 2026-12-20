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
    private static Task Trust_in_function_promises(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proved checks", A_lemma_may_use_the_ensures_of_a_function_whose_promises_and_checks_are_all_proved),
                ("ensures depends on assert", A_lemma_does_not_use_an_ensures_that_holds_only_because_of_an_assert),
            ],
            cancellationToken);

    private static async Task A_lemma_may_use_the_ensures_of_a_function_whose_promises_and_checks_are_all_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(TrustedEnsures, cancellationToken);
        IsProved(report, "ok", "ensures h(n) > 0");
        Check.True(Step(report, "t", "lemma call ok(x)").Proved, "the lemma call is Proved");
        Check.True(Operation(report, "t", CoreOperation.DivideInt).Proved, "100 / x is Proved from requires x > 0");
    }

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

    [Test]
    private static async Task A_lemma_trusts_a_function_only_when_each_check_inside_it_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Source, string Lemma, string Ensures, bool Trusted)[] rows =
        [
            ("fn h(n: Int) -> Int\n    requires n > 100\n    ensures result == n\n{\n    assert n > 100\n    return n\n}\n\n"
                + "lemma big(n: Int)\n    requires n > 100\n    ensures h(n) == n\n{\n}\n", "big", "ensures h(n) == n", true),
            ("fn h(n: Int) -> Int\n    ensures result == n\n{\n    assert n > 5\n    return n\n}\n\n"
                + "lemma same(n: Int)\n    ensures h(n) == n\n{\n}\n", "same", "ensures h(n) == n", false),
            ("type Pos = Int where value > 0\n\nfn p(n: Int) -> Pos\n    requires n > 0\n    ensures result == n\n{\n    return n\n}\n\n"
                + "lemma pp(n: Int)\n    requires n > 0\n    ensures p(n) == n\n{\n}\n", "pp", "ensures p(n) == n", true),
            ("type Pos = Int where value > 0\n\nfn q(n: Int) -> Pos\n    ensures result == n\n{\n    return n\n}\n\n"
                + "lemma qq(n: Int)\n    ensures q(n) == n\n{\n}\n", "qq", "ensures q(n) == n", false),
            ("fn g(n: Int) -> Int\n    requires n > 5\n    ensures result == n\n{\n    assert n > 5\n    return n\n}\n\n"
                + "fn h(n: Int) -> Int\n    requires n > 5\n    ensures result == n\n{\n    return g(n)\n}\n\n"
                + "lemma deep(n: Int)\n    requires n > 5\n    ensures h(n) == n\n{\n}\n", "deep", "ensures h(n) == n", true),
            ("fn g(n: Int) -> Int\n    ensures result == n\n{\n    assert n > 5\n    return n\n}\n\n"
                + "fn h(n: Int) -> Int\n    ensures result == n\n{\n    return g(n)\n}\n\n"
                + "lemma deep(n: Int)\n    ensures h(n) == n\n{\n}\n", "deep", "ensures h(n) == n", false),
            ("fn u(n: Int) -> Int\n    requires n >= 0\n    ensures result == n\n{\n    var r: Result<Int, Text> = Ok(n)\n    if n < 0 {\n        r = Err(\"negative\")\n    }\n    return r.unwrap()\n}\n\n"
                + "lemma uu(n: Int)\n    requires n >= 0\n    ensures u(n) == n\n{\n}\n", "uu", "ensures u(n) == n", true),
            ("fn u(n: Int) -> Int\n    ensures result == n\n{\n    var r: Result<Int, Text> = Ok(n)\n    if n < 0 {\n        r = Err(\"negative\")\n    }\n    return r.unwrap()\n}\n\n"
                + "lemma uu(n: Int)\n    ensures u(n) == n\n{\n}\n", "uu", "ensures u(n) == n", false),
        ];
        foreach ((string source, string lemma, string ensures, bool trusted) in rows)
        {
            VerificationReport report = Verify(source, cancellationToken);
            PromiseVerdict verdict = Promise(report, lemma, ensures);
            Check.Equal(trusted, verdict.Proved, lemma + " '" + ensures + "': " + verdict.Reason);
            if (report.Asserts.Count > 0)
            {
                Check.Equal(trusted, report.Asserts.All(static a => a.Proved), lemma + ": verify lists each assert, and the lemma trusts the function only when they are all Proved (D-358, D-426)");
            }

            if (!trusted)
            {
                Check.Contains("only made as the program runs", verdict.Reason);
            }
        }
    }

    [Test]
    private static async Task A_lemma_call_checks_byte_inputs_and_the_rules_of_record_fields(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Box = "type Pos = Int where value > 0\n\nrecord Box {\n    p: Pos\n    b: Byte\n}\n\nlemma l(box: Box, c: Byte)\n    ensures c <= 255\n{\n}\n\n"
            + "record Wrap {\n    box: Box\n}\n\nlemma m(w: Wrap)\n    ensures w.box.p > 0 and w.box.b <= 255\n{\n}\n\n";
        (string Source, string Call, bool Proved, string Why)[] rows =
        [
            (Box + "fn t(x: Int, c: Byte, d: Byte) -> Int\n    requires x > 5 and x < 1000\n{\n    l(Box(p: x - 5, b: d), c)\n    return x\n}\n", "lemma call l(", true, string.Empty),
            (Box + "fn t(x: Int, c: Byte, d: Byte) -> Int\n    requires x > 0 and x < 1000\n{\n    l(Box(p: x - 5, b: d), c)\n    return x\n}\n", "lemma call l(", false, "field p of the value given for 'box' may break the rule of its type Pos"),
        ];
        foreach ((string source, string call, bool proved, string why) in rows)
        {
            VerificationReport report = Verify(source, cancellationToken);
            ProofStepVerdict step = Step(report, "t", call);
            Check.Equal(proved, step.Proved, step.Text + ": " + step.Reason);
            Check.Contains(why, step.Reason);
            IsProved(report, "m", "ensures w.box.p > 0 and w.box.b <= 255");
            Check.True(report.Results.Any(static r => r.Obligation.Limitation is { } l && l.StartsWith("the value given for 'c' may not fit in a Byte", StringComparison.Ordinal) && r.Proved),
                "the Byte input c is checked at the call and fits");
            Check.True(report.Results.Any(static r => r.Obligation.Limitation is { } l && l.StartsWith("field b of the value given for 'box' may not fit in a Byte", StringComparison.Ordinal) && r.Proved),
                "the Byte field b is checked at the call and fits");
        }
    }
}
