using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class Review2FoundTests
{
    [Test(FullGate = true)]
    private static Task Foreign_calls_agree_in_both_execution_modes(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Name, string Source, string Output)>(
            [
                ("review2-bigmul",
                    "foreign \"System.Math\" {\n    fn BigMul(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{BigMul(3, 4)}\")\n}\n",
                    "12\n"),
                ("review2-console",
                    "foreign \"System.Console\" {\n    fn WriteLine(line: Text)\n}\n\nfn main() {\n    print(\"a\")\n    WriteLine(\"b\")\n    print(\"c\")\n}\n",
                    "a\nb\nc\n"),
            ],
            static row => row.Name,
            static (row, token) => BindingKit.SameEverywhereAsync(row.Name, row.Source, row.Output, 0, null, token),
            cancellationToken);

    [Test(FullGate = true)]
    private static Task Padded_foreign_type_name_diagnostics_and_build(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("type name that check accepts is also one build accepts", A_type_name_that_check_accepts_is_also_one_build_accepts),
                ("D-204 surrounding spaces in a type name", D204_a_type_name_with_spaces_around_it_is_refused_with_a_safe_fix),
            ],
            cancellationToken);

    private static async Task A_type_name_that_check_accepts_is_also_one_build_accepts(CancellationToken cancellationToken)
    {
        string text = "foreign \" System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(2, 5)}\")\n}\n";
        CheckedFile file = await BindingKit.CheckAsync(text, cancellationToken, "review2-padded.agni").ConfigureAwait(false);
        if (file.HasErrors)
        {
            return;
        }

        using CodeGenKit kit = CodeGenKit.Open("review2-padded");
        ProcessResult run = await kit.CompileAndRunAsync(text, "review2-padded.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal("5\n", run.Output, "the checker accepted the padded type name, so the compiled program must run: " + run.Error);
    }

    private static async Task D204_a_type_name_with_spaces_around_it_is_refused_with_a_safe_fix(CancellationToken cancellationToken)
    {
        string text = "foreign \" System.Math \" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\nfn main() {\n    print(\"{Max(2, 5)}\")\n}\n";
        CheckedFile withReferences = await BindingKit.CheckAsync(text, cancellationToken, "review2-padded.agni").ConfigureAwait(false);
        CheckedFile withoutReferences = Checker.Check(Parser.Parse(new SourceFile("review2-padded.agni", text)));
        foreach (CheckedFile file in new[] { withReferences, withoutReferences })
        {
            Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
            Check.True(errors.Length == 1 && errors[0].Code == DiagnosticCodes.ForeignTypeNotFound.Code, "one AGNI2200 at the name, got:\n" + DiagnosticText.Format(errors));
            Check.Equal(8, errors[0].Location.Span.Start, "the error points at the type name");
            Check.True(errors[0].Fixes.Count == 1 && errors[0].Fixes[0].IsMachineSafe, "the fix is machine-safe");
            FixResult fixedText = FixApplier.Apply(new SourceFile("review2-padded.agni", text), errors);
            Check.Equal(text.Replace("\" System.Math \"", "\"System.Math\"", StringComparison.Ordinal), fixedText.Text, "the fix removes the spaces");
        }
    }
}
