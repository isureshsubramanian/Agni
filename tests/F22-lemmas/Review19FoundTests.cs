using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class Review19FoundTests
{
    private const string WrongCalcInLoop =
        "fn t(a: Int) -> Int {\n    var w = 0\n    for i in 0..1 {\n        w += a\n        calc { i == 5 }\n    }\n    return w * w\n}\n\n"
        + "fn main() {\n    print(\"{t(3037000500)}\")\n}\n";

    private const string HoleLemmaInLoop =
        "lemma bad(n: Int)\n    ensures n > 1000000\n{\n    ??\n}\n\n"
        + "fn t(a: Int) -> Int {\n    var w = 0\n    for i in 0..1 {\n        w += a\n        bad(i)\n    }\n    return w * w\n}\n\n"
        + "fn main() {\n    print(\"{t(3037000500)}\")\n}\n";

    private const string OpenedAssert =
        "fn g(n: Int) -> Int {\n    assert n > 100\n    return 0\n}\n\n"
        + "fn inv(x: Int) -> Int {\n    calc { g(x) == 0 }\n    return 100 / x\n}\n";

    private const string UnmetRequiresInLemma =
        "fn pos_only(n: Int) -> Int\n    requires n > 0\n{\n    return n\n}\n\n"
        + "lemma bad(n: Int)\n    ensures n > 0\n{\n    let y = pos_only(n)\n}\n\n"
        + "fn inv(x: Int) -> Int {\n    bad(x)\n    return 100 / x\n}\n";

    private const string BrokenEnsures =
        "fn f(n: Int) -> Int\n    ensures result > 100\n{\n    return n\n}\n\n";

    private const string BrokenEnsuresInLemma =
        BrokenEnsures
        + "lemma big(n: Int)\n    ensures n > 100\n{\n    let y = f(n)\n}\n\n"
        + "fn inv(x: Int) -> Int {\n    big(x)\n    return 100 / x\n}\n";

    private const string BrokenEnsuresInCalc =
        BrokenEnsures
        + "fn inv(x: Int) -> Int {\n    calc { f(x) == x }\n    return 100 / x\n}\n";

    private const string CallInCalc =
        "fn dbl(n: Int) -> Int\n    ensures result == n + n\n{\n    return n + n\n}\n\n"
        + "fn twice(n: Int) -> Int {\n    calc { dbl(n) == n + n }\n    return n + n\n}\n";

    private const string CallInLemma =
        "fn slow(n: Int) -> Int {\n    return n + n\n}\n\n"
        + "lemma same(n: Int)\n    ensures slow(n) == n + n\n{\n}\n\n"
        + "fn twice(n: Int) -> Int {\n    same(n)\n    return n + n\n}\n";

    private const string OverflowingArgument =
        "lemma fits(n: Int)\n    ensures n <= 9223372036854775807\n{\n}\n\n"
        + "fn t(x: Int) -> Int {\n    fits(x + 1)\n    return x + 1\n}\n";

    private const string ArgumentBreaksRule =
        "type Pos = Int where value > 0\n\n"
        + "lemma l(q: Pos)\n    ensures q > 0\n{\n}\n\n"
        + "fn t(x: Int) -> Int {\n    l(x - 5)\n    return 100 / (x - 5)\n}\n";

    private static OverflowVerdict Operation(VerificationReport report, string function, CoreOperation operation)
    {
        OverflowVerdict? found = report.Overflows.LastOrDefault(o => string.Equals(o.Function, function, StringComparison.Ordinal) && o.Operation.Operation == operation);
        return found ?? throw new CheckFailedException($"no {operation} in {function}");
    }

    private static void NotProved(VerificationReport report, string function, CoreOperation operation, string why)
    {
        OverflowVerdict verdict = Operation(report, function, operation);
        Check.True(!verdict.Proved, $"{operation} in {function} is not Proved: {why}");
    }

    [Test(FullGate = true)]
    private static Task Unproved_loop_proof_steps(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("failing calc verdict", A_calc_step_that_fails_inside_a_loop_does_not_prove_a_product_after_the_loop),
                ("failing calc runtime check", A_built_program_keeps_the_check_of_a_product_after_a_loop_with_a_failing_calc_step),
                ("unproved lemma verdict", A_lemma_with_a_hole_called_inside_a_loop_does_not_prove_a_product_after_the_loop),
                ("unproved lemma runtime check", A_built_program_keeps_the_check_of_a_product_after_a_loop_that_calls_an_unproved_lemma),
            ],
            cancellationToken);

    private static async Task A_calc_step_that_fails_inside_a_loop_does_not_prove_a_product_after_the_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(WrongCalcInLoop, cancellationToken);
        NotProved(report, "t", CoreOperation.MultiplyInt, "w * w overflows for a = 3037000500; the loop fact w == 0 was taken from a loop body whose calc step i == 5 does not hold");
    }

    private static Task A_built_program_keeps_the_check_of_a_product_after_a_loop_with_a_failing_calc_step(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "r19calcloop",
            WrongCalcInLoop,
            string.Empty,
            "Agni stopped the program: whole-number overflow in 3037000500 * 3037000500 at r19calcloop.agni:7:14",
            cancellationToken);

    private static async Task A_lemma_with_a_hole_called_inside_a_loop_does_not_prove_a_product_after_the_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(HoleLemmaInLoop, cancellationToken);
        NotProved(report, "t", CoreOperation.MultiplyInt, "w * w overflows for a = 3037000500; the loop fact w == 0 came from a body that relies on an unfinished lemma");
    }

    private static Task A_built_program_keeps_the_check_of_a_product_after_a_loop_that_calls_an_unproved_lemma(CancellationToken cancellationToken) =>
        CodeGenKit.StopsAsync(
            "r19holeloop",
            HoleLemmaInLoop,
            string.Empty,
            "Agni stopped the program: whole-number overflow in 3037000500 * 3037000500 at r19holeloop.agni:13:14",
            cancellationToken);

    [Test(FullGate = true)]
    private static Task Lemma_and_calc_trust_in_callees(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("callee assert", Opening_a_function_in_a_calc_does_not_assume_that_its_asserts_hold),
                ("unmet requires", A_lemma_that_calls_a_function_without_meeting_its_requires_is_not_proved),
                ("broken ensures in lemma", A_lemma_that_uses_a_broken_ensures_of_a_function_is_not_proved),
                ("broken ensures in calc", A_calc_that_uses_a_broken_ensures_of_a_function_does_not_prove_later_code),
            ],
            cancellationToken);

    private static async Task Opening_a_function_in_a_calc_does_not_assume_that_its_asserts_hold(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(OpenedAssert, cancellationToken);
        NotProved(report, "inv", CoreOperation.DivideInt, "g is never run by the calc, so its assert n > 100 tells nothing about x; inv(0) divides by zero");
    }

    private static async Task A_lemma_that_calls_a_function_without_meeting_its_requires_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(UnmetRequiresInLemma, cancellationToken);
        Check.True(!Promise(report, "bad", "ensures n > 0").Proved, "bad proves n > 0 only by assuming the requires of pos_only, which no one checks because a lemma never runs");
        NotProved(report, "inv", CoreOperation.DivideInt, "inv(0) divides by zero");
    }

    private static async Task A_lemma_that_uses_a_broken_ensures_of_a_function_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(BrokenEnsuresInLemma, cancellationToken);
        Check.True(!Promise(report, "big", "ensures n > 100").Proved, "big uses the ensures of f, which is Broken, and f is never run by the lemma");
        NotProved(report, "inv", CoreOperation.DivideInt, "inv(0) divides by zero");
    }

    private static async Task A_calc_that_uses_a_broken_ensures_of_a_function_does_not_prove_later_code(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(BrokenEnsuresInCalc, cancellationToken);
        NotProved(report, "inv", CoreOperation.DivideInt, "the calc opens f and also trusts its Broken ensures result > 100, so it concludes x > 100; inv(0) divides by zero");
    }

    [Test(FullGate = true)]
    private static async Task A_call_inside_a_calc_does_not_make_real_arithmetic_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(CallInCalc, cancellationToken);
        NotProved(report, "twice", CoreOperation.AddInt, "proof arithmetic is maths (D-20, D-303); dbl(n) is never called, so its result being a whole number says nothing about n + n; twice(4611686018427387904) overflows");
    }

    [Test(FullGate = true)]
    private static async Task A_lemma_about_a_call_does_not_make_real_arithmetic_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(CallInLemma, cancellationToken);
        NotProved(report, "twice", CoreOperation.AddInt, "slow(n) == n + n is maths; slow is never called, so n + n may still overflow for n = 4611686018427387904");
    }

    [Test(FullGate = true)]
    private static async Task A_lemma_argument_that_overflows_is_not_taken_as_a_whole_number(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(OverflowingArgument, cancellationToken);
        NotProved(report, "t", CoreOperation.AddInt, "fits(x + 1) passes the maths value x + 1, which may be above the largest Int, while fits was proved assuming its parameter is a 64-bit Int; t(9223372036854775807) overflows");
    }

    [Test(FullGate = true)]
    private static async Task A_lemma_argument_that_breaks_the_range_rule_of_its_parameter_is_not_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(ArgumentBreaksRule, cancellationToken);
        Check.True(!Step(report, "t", "lemma call l(x - 5)").Proved, "x - 5 may be 0 or less, which breaks the rule of Pos, and nothing checks the rule because a lemma never runs");
        NotProved(report, "t", CoreOperation.DivideInt, "t(5) divides by zero");
    }
}
