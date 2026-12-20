using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Loops.LoopKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Loops;

internal static class Review13FoundTests
{
    private const string Next =
        "fn next(x: Int) -> Int\n    ensures result > x\n{\n    return x + 1\n}\n\n";

    private const string EmptyForallRequires =
        Next
        + "fn g(a: Int) -> Int\n    requires forall j in 0..0: next(a) > j\n{\n    return a + 1\n}\n\n";

    private const string EmptyForallInvariant =
        Next
        + "fn f(a: Int) -> Int {\n    var i = 0\n    while i < 1\n        invariant forall j in 0..0: next(a) > j\n        decreases 1 - i\n    {\n        i += 1\n    }\n    return a + 1\n}\n\n";

    private static void NotProvedSafe(VerificationReport report, string function, string where, Agni.Core.CoreProgram program)
    {
        OverflowVerdict? found = report.Overflows.FirstOrDefault(o =>
            string.Equals(o.Function, function, StringComparison.Ordinal)
            && string.Equals(Verifier.Where(program, o.Operation.Span), where, StringComparison.Ordinal));
        Check.True(found is not null, $"an overflow check in {function} at {where}");
        Check.True(!found!.Proved, $"the overflow check in {function} at {where} is not proved safe, but it is: {found.Reason}");
    }

    [Test(FullGate = true)]
    private static Task Empty_forall_call_facts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("requires proof", A_call_fact_from_inside_an_empty_forall_in_a_requires_does_not_prove_an_overflow_safe),
                ("invariant proof", A_call_fact_from_inside_an_empty_forall_in_an_invariant_does_not_prove_an_overflow_safe),
                ("compiled execution", The_compiled_program_stops_like_the_interpreter_after_an_empty_forall_requires),
            ],
            cancellationToken);

    private static async Task A_call_fact_from_inside_an_empty_forall_in_a_requires_does_not_prove_an_overflow_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Agni.Core.CoreProgram program = Lower(EmptyForallRequires);
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        NotProvedSafe(report, "g", "line 10, column 14", program);
    }

    private static async Task A_call_fact_from_inside_an_empty_forall_in_an_invariant_does_not_prove_an_overflow_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Agni.Core.CoreProgram program = Lower(EmptyForallInvariant);
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        NotProvedSafe(report, "f", "line 15, column 14", program);
    }

    private static async Task The_compiled_program_stops_like_the_interpreter_after_an_empty_forall_requires(CancellationToken cancellationToken)
    {
        string source = EmptyForallRequires + "fn main() {\n    print(\"{g(9_223_372_036_854_775_807)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r13forall",
            source,
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at r13forall.agni:10:14",
            cancellationToken).ConfigureAwait(false);
    }

    [Test(FullGate = true)]
    private static Task Quantifier_index_safety_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("exists before witness", An_exists_that_reads_outside_the_list_before_its_witness_is_not_proved),
                ("negated forall", A_negated_forall_that_reads_outside_the_list_is_not_proved),
            ],
            cancellationToken);

    private static async Task An_exists_that_reads_outside_the_list_before_its_witness_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn h(xs: List<Int>) -> Int\n    requires xs.length == 1 and xs[0] > 0\n    ensures exists i in -1..1: xs[i] > 0\n{\n    return 0\n}\n\n"
            + "fn main() {\n    print(\"{h([5])}\")\n}\n",
            cancellationToken);
        NotSure(report, "h", "ensures exists i in -1..1: xs[i] > 0", string.Empty);
    }

    private static async Task A_negated_forall_that_reads_outside_the_list_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn k(xs: List<Int>) -> Int\n    requires xs.length == 1 and xs[0] > 0\n    ensures (xs.length == 1 or xs[1] == 7) and not (forall i in 0..2: xs[i] > 0)\n{\n    return 0\n}\n\n"
            + "fn main() {\n    print(\"{k([5])}\")\n}\n",
            cancellationToken);
        NotSure(report, "k", "ensures (xs.length == 1 or xs[1] == 7) and not (forall i in 0..2: xs[i] > 0)", string.Empty);
    }

    [Test(FullGate = true)]
    private static Task Recursive_ensures_verification(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("direct recursive ensures", Verify_does_not_crash_on_an_ensures_that_calls_its_own_function),
                ("mutual ensures", Verify_does_not_crash_on_two_ensures_that_call_each_other),
            ],
            cancellationToken);

    private static async Task Verify_does_not_crash_on_an_ensures_that_calls_its_own_function(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("r13-self-ensures");
        await kit.WriteAsync(
            "self.agni",
            "fn f(n: Int) -> Int\n    ensures f(n) == result\n{\n    return 0\n}\n\nfn main() {\n    print(\"{f(3)}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "self.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "agni verify finishes without crashing. " + result.Error.Split('\n')[0]);
        Check.Contains("not sure  f  ensures f(n) == result", result.Output);
    }

    private static async Task Verify_does_not_crash_on_two_ensures_that_call_each_other(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("r13-mutual-ensures");
        await kit.WriteAsync(
            "pair.agni",
            "fn f(n: Int) -> Int\n    ensures g(n) == result\n{\n    return 0\n}\n\nfn g(n: Int) -> Int\n    ensures f(n) == result\n{\n    return 0\n}\n\nfn main() {\n    print(\"{f(3)}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "pair.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "agni verify finishes without crashing. " + result.Error.Split('\n')[0]);
        Check.Contains("not sure  f  ensures g(n) == result", result.Output);
    }

    [Test(FullGate = true)]
    private static Task Function_value_termination_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("indirect recursion", A_function_that_calls_itself_through_a_function_value_is_not_proved_to_finish),
                ("nonterminating function value", A_caller_of_a_function_value_is_not_proved_when_the_value_may_not_finish),
            ],
            cancellationToken);

    private static async Task A_function_that_calls_itself_through_a_function_value_is_not_proved_to_finish(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn spin(n: Int) -> Int\n    decreases n\n{\n    if n <= 0 {\n        return 0\n    }\n    let g = spin\n    return g(n)\n}\n\n"
            + "fn uses(n: Int) -> Int\n    ensures result == 1\n{\n    let x = spin(n)\n    return 1\n}\n\n"
            + "fn main() {\n    print(\"{uses(3)}\")\n}\n",
            cancellationToken);
        Check.True(!Loop(report, "spin", "decreases n").Proved, "'decreases n' in spin is not proved");
        NotSure(report, "uses", "ensures result == 1", "may not finish");
    }

    private static async Task A_caller_of_a_function_value_is_not_proved_when_the_value_may_not_finish(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn apply(g: fn(Int) -> Int, v: Int) -> Int\n    ensures result == 1\n{\n    let y = g(v)\n    return 1\n}\n\n"
            + "fn spin(n: Int) -> Int {\n    var k = n\n    while k != 0 {\n        k = k - 1\n    }\n    return 0\n}\n\n"
            + "fn main() {\n    print(\"{apply(spin, -1)}\")\n}\n",
            cancellationToken);
        NotSure(report, "apply", "ensures result == 1", "may not finish");
    }

    [Test(FullGate = true)]
    private static async Task An_invariant_whose_own_arithmetic_can_overflow_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = LoopKit.Verify(
            "fn inv(a: Int) -> Int\n    requires a >= 0\n{\n    var i = 0\n    while i < 1\n        invariant a + 1 > 0\n        decreases 1 - i\n    {\n        i += 1\n    }\n    return i\n}\n",
            cancellationToken);
        LoopVerdict verdict = Loop(report, "inv", "invariant a + 1 > 0");
        Check.True(!verdict.Proved, "'invariant a + 1 > 0' is not proved (D-266): inv(9223372036854775807) stops with an overflow in the invariant check");
    }
}
