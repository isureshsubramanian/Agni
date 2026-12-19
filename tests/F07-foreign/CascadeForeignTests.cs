using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class CascadeForeignTests
{
    private const string Later = "fn later() {\n    print(nosuch)\n}\n";

    [Test]
    private static async Task A_foreign_block_missing_its_close_brace_gives_one_error_pointing_at_the_open_brace(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\n";
        CheckedFile file = await BindingKit.CheckAsync(text, cancellationToken).ConfigureAwait(false);
        Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.True(errors.Length == 1 && errors[0].Code == DiagnosticCodes.MissingClosingBracket.Code, DiagnosticText.Format(errors));
        Check.Equal("{", text.Substring(errors[0].Related[0].Location.Span.Start, 1));
        CheckedFile later = await BindingKit.CheckAsync(text + Later, cancellationToken).ConfigureAwait(false);
        Check.Equal(
            DiagnosticCodes.MissingClosingBracket.Code + "," + DiagnosticCodes.UnknownName.Code,
            string.Join(",", later.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code)));
    }

    [Test]
    private static async Task A_binding_line_missing_its_close_paren_is_not_also_compared_with_dotnet(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int\n}\n";
        foreach (string source in new[] { text, text + Later })
        {
            CheckedFile file = await BindingKit.CheckAsync(source, cancellationToken).ConfigureAwait(false);
            string expected = source == text
                ? DiagnosticCodes.MissingClosingBracket.Code
                : DiagnosticCodes.MissingClosingBracket.Code + "," + DiagnosticCodes.UnknownName.Code;
            Check.Equal(expected, string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code)));
        }
    }

    [Test]
    private static async Task A_broken_generic_list_on_a_binding_is_not_also_reported_as_not_yet_supported(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Max<T(a: Int, b: Int) -> Int\n}\n";
        CheckedFile file = await BindingKit.CheckAsync(text, cancellationToken).ConfigureAwait(false);
        Check.Equal(DiagnosticCodes.UnexpectedToken.Code, string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code)));
    }

    [Test]
    private static async Task A_call_to_a_broken_binding_adds_no_error_of_its_own(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int -> Int\n}\nfn main() {\n    print(Max(1))\n}\n";
        CheckedFile file = await BindingKit.CheckAsync(text, cancellationToken).ConfigureAwait(false);
        Check.Equal(DiagnosticCodes.MissingClosingBracket.Code, string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code)));
    }
}
