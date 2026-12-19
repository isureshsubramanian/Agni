using Agni.Diagnostics;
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
    private static async Task Loop_and_function_promises_accept_supported_forms(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source)[] cases =
        [
            ("range variable in invariant",
                "fn total(n: Int) -> Int {\n    var sum = 0\n    for i in 0..n\n        invariant sum >= 0 and i >= 0\n    {\n        sum += i\n    }\n    return sum\n}\n"),
            ("quantifiers in promises",
                "fn first(xs: List<Int>, s: Set<Int>) -> Int\n    requires xs.length > 0\n    requires forall x in xs: x > 0\n    requires exists x in s: x == 1\n"
                + "    ensures exists i in 0..xs.length: xs[i] == result\n{\n    return xs[0]\n}\n"),
            ("recursive function measure",
                "fn down(n: Int) -> Int\n    requires n >= 0\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Accepted(CheckText(row.Source));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task A_quantifier_outside_a_promise_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn f(xs: List<Int>) -> Bool {\n    return forall x in xs: x > 0\n}\n", DiagnosticCodes.QuantifierOutsidePromise);
        Check.Equal("forall", Underlined(error), "underlined");
    }

    [Test]
    private static async Task Unsupported_loop_promise_forms_report_one_diagnostic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, DiagnosticCodeInfo Code, string? Underline, string? Message)[] cases =
        [
            ("numeric quantifier source",
                "fn f(n: Int) -> Int\n    ensures exists x in n: x == result\n{\n    return n\n}\n",
                DiagnosticCodes.QuantifierSource, "n", "a list, a set or a range"),
            ("duplicate loop decreases",
                While("        decreases n - i\n        decreases n\n"),
                DiagnosticCodes.DecreasesTwice, "decreases", null),
            ("duplicate function decreases",
                "fn down(n: Int) -> Int\n    decreases n\n    decreases n + 1\n{\n    return n\n}\n",
                DiagnosticCodes.DecreasesTwice, null, null),
            ("for loop decreases",
                "fn total(n: Int) -> Int {\n    var sum = 0\n    for i in 0..n\n        decreases n - i\n    {\n        sum += i\n    }\n    return sum\n}\n",
                DiagnosticCodes.DecreasesOnFor, null, "always finishes"),
            ("list loop item in invariant",
                "fn total(xs: List<Int>) -> Int {\n    var sum = 0\n    for x in xs\n        invariant x >= 0\n    {\n        sum += x\n    }\n    return sum\n}\n",
                DiagnosticCodes.LoopValueInInvariant, "x", null),
            ("side effect in invariant",
                "fn noted(n: Int) -> Int {\n    print(\"n is {n}\")\n    return n\n}\n\n" + While("        invariant noted(i) >= 0\n"),
                DiagnosticCodes.PromiseHasSideEffect, null, null),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic error = RejectedWith(row.Source, row.Code);
                if (row.Underline is string underline)
                {
                    Check.Equal(underline, Underlined(error), "underlined");
                }

                if (row.Message is string message)
                {
                    Check.Contains(message, error.Message);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Invalid_quantifiers_and_promise_types_report_expected_codes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string[] Sources, DiagnosticCodeInfo Code)[] cases =
        [
            ("map quantifier source", ["fn f(m: Map<Text, Int>) -> Int\n    requires forall k in m: k != \"\"\n{\n    return m.length\n}\n"], DiagnosticCodes.NotYetSupported),
            ("non-boolean quantifier body", ["fn f(xs: List<Int>) -> Int\n    requires forall x in xs: x + 1\n{\n    return 0\n}\n"], DiagnosticCodes.TypeMismatch),
            ("invariant and decreases types",
                [While("        invariant i + 1\n"), While("        decreases i < n\n")], DiagnosticCodes.TypeMismatch),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (string source in row.Sources)
                {
                    Check.Equal(row.Code.Code, Codes(CheckText(source)));
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
}
