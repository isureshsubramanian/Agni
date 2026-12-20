using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class Review7FoundTests
{
    [Test(FullGate = true)]
    private static async Task The_fix_offered_for_None_given_to_a_function_type_is_a_type_Agni_accepts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic absent = BodyRejectedWith("    let o: fn(Int) -> Int = None", DiagnosticCodes.TypeMismatch);
        Check.True(
            !absent.Message.Contains("fn(Int) -> Int?'", StringComparison.Ordinal),
            "the hint names 'fn(Int) -> Int?', which is a function giving back Int?, not a function value that may be absent:\n" + absent.Message);
        Diagnostic twice = BodyRejectedWith("    let o: fn(Int) -> Int? = None", DiagnosticCodes.TypeMismatch);
        Check.True(
            !twice.Message.Contains("Int??", StringComparison.Ordinal),
            "the hint names a type ending in '??', which AGNI2407 refuses:\n" + twice.Message);
    }

    [Test(FullGate = true)]
    private static async Task A_bracketed_function_type_is_one_error_not_two(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn main() {\n    let o: (fn(Int) -> Int)? = None\n    print(\"x\")\n}\n");
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(static d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 1, "one mistake gives one error (D-193), but got:\n" + DiagnosticText.Format(errors));
    }
}
