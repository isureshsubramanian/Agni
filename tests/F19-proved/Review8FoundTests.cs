using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class Review8FoundTests
{
    private const string OwnedCallee =
        "record Acct {\n    bal: Int\n}\n\n"
        + "fn take(owned a: Acct) -> Int\n    ensures result == a.bal\n{\n    a.bal = 9_223_372_036_854_775_807\n    return a.bal\n}\n\n"
        + "fn next(x: Int) -> Int\n    requires x >= 0 and x <= 10\n{\n    let a = Acct(bal: x)\n    let r = take(owned a)\n    return r + 1\n}\n\n"
        + "fn same(x: Int) -> Int\n    requires x >= 0 and x <= 10\n    ensures result == x\n{\n    let a = Acct(bal: x)\n    return take(owned a)\n}\n\n";

    private const string LoopConditionChange =
        "fn tick(mut k: Int) -> Bool\n    ensures result\n{\n    k = k + 1\n    return true\n}\n\n"
        + "fn after(n: Int) -> Int {\n    var k = 0\n    while k < 10 and tick(mut k) {\n        print(\"{k}\")\n    }\n    return n + 1\n}\n\n";

    [Test(FullGate = true)]
    private static Task Mutation_proof_and_runtime_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("owned argument proof", An_owned_parameter_changed_by_the_callee_is_not_the_value_the_caller_passed),
                ("owned argument runtime", An_owned_parameter_change_does_not_make_the_compiled_program_wrap),
                ("loop condition proof", A_local_changed_by_a_mut_call_in_a_loop_condition_is_not_kept_from_before_the_loop),
                ("loop condition runtime", A_loop_condition_that_changes_a_local_does_not_make_the_compiled_program_wrap),
            ],
            cancellationToken);

    private static async Task An_owned_parameter_changed_by_the_callee_is_not_the_value_the_caller_passed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(OwnedCallee, cancellationToken);
        NotSure(report, "same", "ensures result == x", string.Empty);
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "next");
        Check.Equal(1, overflows.Count, "one addition in next");
        Check.True(!overflows[0].Proved, "r + 1 is not proved: take changed its owned parameter before its ensures was checked, so r is not x");
    }

    private static async Task An_owned_parameter_change_does_not_make_the_compiled_program_wrap(CancellationToken cancellationToken)
    {
        string source = OwnedCallee + "fn main() {\n    print(\"{next(3)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r8owned",
            source,
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at r8owned.agni:17:14",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task A_local_changed_by_a_mut_call_in_a_loop_condition_is_not_kept_from_before_the_loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(LoopConditionChange, cancellationToken);
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "after");
        Check.Equal(1, overflows.Count, "one addition in after");
        Check.True(!overflows[0].Proved, "n + 1 after the loop is not proved: the loop does end, once tick has raised k to 10");
    }

    private static async Task A_loop_condition_that_changes_a_local_does_not_make_the_compiled_program_wrap(CancellationToken cancellationToken)
    {
        string source = LoopConditionChange + "fn main() {\n    print(\"{after(9_223_372_036_854_775_807)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r8loopcond",
            source,
            "1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n",
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at r8loopcond.agni:13:14",
            cancellationToken).ConfigureAwait(false);
    }

    [Test(FullGate = true)]
    private static Task Float_collection_equality_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("float collection proof", A_list_or_map_of_floats_is_not_proved_equal_to_itself),
                ("float collection runtime", A_float_list_compared_with_itself_still_agrees_with_the_interpreter),
            ],
            cancellationToken);

    private static async Task A_list_or_map_of_floats_is_not_proved_equal_to_itself(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "record Box {\n    v: Float\n}\n\n"
            + "fn same_list(xs: List<Float>) -> Bool\n    ensures result\n{\n    return xs == xs\n}\n\n"
            + "fn same_map(m: Map<Int, Float>) -> Bool\n    ensures result\n{\n    return m == m\n}\n\n"
            + "fn same_boxes(bs: List<Box>) -> Bool\n    ensures result\n{\n    return bs == bs\n}\n\n"
            + "fn skip(xs: List<Float>, n: Int) -> Int {\n    if xs == xs {\n        return 0\n    }\n    return n + 1\n}\n",
            cancellationToken);
        NotSure(report, "same_list", "ensures result", string.Empty);
        NotSure(report, "same_map", "ensures result", string.Empty);
        NotSure(report, "same_boxes", "ensures result", string.Empty);
        Check.True(!Overflows(report, "skip")[0].Proved, "n + 1 is reachable: [NaN] == [NaN] is false");
    }

    private static async Task A_float_list_compared_with_itself_still_agrees_with_the_interpreter(CancellationToken cancellationToken)
    {
        string source =
            "fn skip(xs: List<Float>, n: Int) -> Int {\n    if xs == xs {\n        return 0\n    }\n    return n + 1\n}\n\n"
            + "fn main() {\n    let zero = 0.0\n    print(\"{skip([zero / zero], 9_223_372_036_854_775_807)}\")\n}\n";
        await BehaviourKit.SameAsInterpreterAsync(
            "r8nan",
            source,
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at r8nan.agni:5:14",
            cancellationToken).ConfigureAwait(false);
    }

    [Test(FullGate = true)]
    private static Task Call_and_branch_soundness_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("broken requires", A_requires_broken_by_a_call_inside_a_promise_or_a_test_is_not_proved),
                ("repeated dynamic calls", A_call_through_a_function_value_is_not_remembered_as_the_same_answer),
                ("dynamic recursion", A_function_that_calls_itself_through_a_function_value_may_not_finish),
                ("unreachable branch", A_branch_that_can_never_run_is_proved_without_a_refused_certificate),
            ],
            cancellationToken);

    private static async Task A_requires_broken_by_a_call_inside_a_promise_or_a_test_is_not_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport inPromise = Verify(
            "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\n"
            + "fn f(a: Int) -> Int\n    ensures g(a) >= 0\n{\n    return g(1)\n}\n",
            cancellationToken);
        NotSure(inPromise, "g", "requires x >= 0", string.Empty);
        VerificationReport inTest = Verify(
            "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\n"
            + "fn f(a: Int) -> Int {\n    return g(1)\n}\n\n"
            + "test \"uses g\" {\n    assert g(-1) == -1\n}\n",
            cancellationToken);
        NotSure(inTest, "g", "requires x >= 0", string.Empty);
    }

    private static async Task A_call_through_a_function_value_is_not_remembered_as_the_same_answer(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "foreign \"System.IO.Path\" {\n    fn GetRandomFileName() -> Text\n}\n\n"
            + "fn fresh() -> Text {\n    return GetRandomFileName()\n}\n\n"
            + "fn call(g: fn() -> Text) -> Text {\n    return g()\n}\n\n"
            + "fn twice() -> Bool\n    ensures result\n{\n    let g = fresh\n    let a = call(g)\n    let b = call(g)\n    return a == b\n}\n",
            cancellationToken);
        NotSure(report, "twice", "ensures result", string.Empty);
    }

    private static async Task A_function_that_calls_itself_through_a_function_value_may_not_finish(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn spin(x: Int) -> Int\n    ensures result == 1\n{\n    let g = spin\n    let y = g(x)\n    return 1\n}\n",
            cancellationToken);
        NotSure(report, "spin", "ensures result == 1", "decreases");
    }

    private static async Task A_branch_that_can_never_run_is_proved_without_a_refused_certificate(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn dead(t: Text, n: Int) -> Int {\n    if t == t {\n        return 0\n    }\n    return n + 1\n}\n",
            cancellationToken);
        OverflowVerdict overflow = Overflows(report, "dead").Single();
        Check.DoesNotContain("the kernel refused", overflow.Reason);
        Check.True(overflow.Proved, "n + 1 sits after 'not (t == t)', which is false, so it is proved: " + overflow.Reason);
    }
}
