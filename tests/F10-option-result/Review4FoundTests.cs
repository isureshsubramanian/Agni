using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.OptionResult;

internal static class Review4FoundTests
{
    private const string Point = "record P {\n    a: Int\n}\n\n";

    [Test(FullGate = true)]
    private static async Task Mut_or_owned_inside_Some_Ok_or_Err_is_rejected_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string made in new[] { "let s = Some(owned p)", "let r: Result<P, Text> = Ok(mut p)", "let e: Result<Int, P> = Err(owned p)" })
        {
            Diagnostic error = RejectedWith(Point + "fn main() {\n    var p = P(a: 1)\n    " + made + "\n    print(\"{p}\")\n}\n", DiagnosticCodes.MarkerDoesNotMatch);
            Check.True(error.Fixes.Count == 1 && error.Fixes[0].IsMachineSafe, made + ": one machine-safe fix that removes the marker");
        }
    }

    [Test(FullGate = true)]
    private static async Task An_unknown_field_of_ForeignError_does_not_list_an_empty_set_of_fields(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn show(e: ForeignError) {\n    print(\"{e.method}\")\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.UnknownField);
        Check.True(!error.Message.Contains("Its fields are .", StringComparison.Ordinal), "message: " + error.Message);
    }

    [Test(FullGate = true)]
    private static async Task A_record_named_like_a_built_in_type_gives_one_error_only(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string name in new[] { "ForeignError", "Result" })
        {
            CheckedFile file = CheckText("record " + name + " {\n    x: Int\n}\n\nfn main() {\n    let e = " + name + "(x: 1)\n    print(\"{e}\")\n}\n");
            Check.Equal(1, file.AllDiagnostics.Count(), name + ": the name is reported once and its uses are not reported again (D-193):\n" + DiagnosticText.Format(file.AllDiagnostics));
        }
    }

    [Test(FullGate = true)]
    private static async Task A_type_absent_twice_gives_one_clear_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string text in new[] { "fn f(x: Int??) {\n    print(\"{x}\")\n}\n", "fn main() {\n    let a: Text?? = None\n    print(\"{a}\")\n}\n" })
        {
            Diagnostic error = RejectedWith(text, DiagnosticCodes.AbsentTwice);
            Check.Equal("??", Underlined(error), text);
        }
    }

    [Test(FullGate = true)]
    private static async Task A_question_mark_on_a_plain_value_passed_with_mut_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Point + "fn ch(mut p: P) {\n    p.a += 1\n}\n\nfn main() {\n    var p = P(a: 1)\n    ch(mut p?)\n}\n");
        Only(file, DiagnosticCodes.NothingToPassOn);
    }
}
