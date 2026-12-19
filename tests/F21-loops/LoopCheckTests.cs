using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Loops;

internal static class LoopCheckTests
{
    private static string While(string promises) =>
        "fn count(n: Int) -> Int {\n    var i = 0\n    while i < n\n" + promises + "    {\n        i += 1\n    }\n    return i\n}\n";

    [Test(Smoke = true)]
    private static async Task Invariant_and_decreases_on_a_while_loop_are_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(While("        invariant 0 <= i\n        invariant i <= n or n < 0\n        decreases n - i\n")));
    }

    [Test]
    private static async Task A_range_loop_value_may_be_used_in_its_invariant(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn total(n: Int) -> Int {\n    var sum = 0\n    for i in 0..n\n        invariant sum >= 0 and i >= 0\n    {\n        sum += i\n    }\n    return sum\n}\n"));
    }

    [Test]
    private static async Task Forall_and_exists_are_accepted_in_promises(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn first(xs: List<Int>, s: Set<Int>) -> Int\n    requires xs.length > 0\n    requires forall x in xs: x > 0\n    requires exists x in s: x == 1\n"
            + "    ensures exists i in 0..xs.length: xs[i] == result\n{\n    return xs[0]\n}\n"));
    }

    [Test]
    private static async Task Decreases_on_a_function_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn down(n: Int) -> Int\n    requires n >= 0\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n"));
    }

    [Test(Smoke = true)]
    private static async Task A_quantifier_outside_a_promise_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn f(xs: List<Int>) -> Bool {\n    return forall x in xs: x > 0\n}\n", DiagnosticCodes.QuantifierOutsidePromise);
        Check.Equal("forall", Underlined(error), "underlined");
    }

    [Test]
    private static async Task A_quantifier_over_a_number_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn f(n: Int) -> Int\n    ensures exists x in n: x == result\n{\n    return n\n}\n", DiagnosticCodes.QuantifierSource);
        Check.Equal("n", Underlined(error), "underlined");
        Check.Contains("a list, a set or a range", error.Message);
    }

    [Test]
    private static async Task A_quantifier_over_a_map_is_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(m: Map<Text, Int>) -> Int\n    requires forall k in m: k != \"\"\n{\n    return m.length\n}\n");
        Check.Equal(DiagnosticCodes.NotYetSupported.Code, Codes(file));
    }

    [Test]
    private static async Task The_quantifier_body_is_a_condition(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(xs: List<Int>) -> Int\n    requires forall x in xs: x + 1\n{\n    return 0\n}\n");
        Check.Equal(DiagnosticCodes.TypeMismatch.Code, Codes(file));
    }

    [Test]
    private static async Task Two_decreases_lines_on_a_loop_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(While("        decreases n - i\n        decreases n\n"), DiagnosticCodes.DecreasesTwice);
        Check.Equal("decreases", Underlined(error), "underlined");
    }

    [Test]
    private static async Task Two_decreases_lines_on_a_function_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn down(n: Int) -> Int\n    decreases n\n    decreases n + 1\n{\n    return n\n}\n", DiagnosticCodes.DecreasesTwice);
    }

    [Test]
    private static async Task Decreases_on_a_for_loop_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(
            "fn total(n: Int) -> Int {\n    var sum = 0\n    for i in 0..n\n        decreases n - i\n    {\n        sum += i\n    }\n    return sum\n}\n",
            DiagnosticCodes.DecreasesOnFor);
        Check.Contains("always finishes", error.Message);
    }

    [Test]
    private static async Task The_item_of_a_for_loop_over_a_list_is_refused_in_its_invariant(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(
            "fn total(xs: List<Int>) -> Int {\n    var sum = 0\n    for x in xs\n        invariant x >= 0\n    {\n        sum += x\n    }\n    return sum\n}\n",
            DiagnosticCodes.LoopValueInInvariant);
        Check.Equal("x", Underlined(error), "underlined");
    }

    [Test]
    private static async Task An_invariant_is_a_condition_and_decreases_a_whole_number(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(DiagnosticCodes.TypeMismatch.Code, Codes(CheckText(While("        invariant i + 1\n"))));
        Check.Equal(DiagnosticCodes.TypeMismatch.Code, Codes(CheckText(While("        decreases i < n\n"))));
    }

    [Test]
    private static async Task Result_and_old_are_refused_in_loop_promises(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic result = RejectedWith(While("        invariant result >= 0\n"), DiagnosticCodes.ResultOutsideEnsures);
        Check.Contains("invariant", result.Message);
        Diagnostic old = RejectedWith(While("        decreases old(n) - i\n"), DiagnosticCodes.OldOutsideEnsures);
        Check.Contains("decreases", old.Message);
    }

    [Test]
    private static async Task A_loop_promise_must_not_change_anything(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string noted = "fn noted(n: Int) -> Int {\n    print(\"n is {n}\")\n    return n\n}\n\n";
        RejectedWith(noted + While("        invariant noted(i) >= 0\n"), DiagnosticCodes.PromiseHasSideEffect);
    }
}
