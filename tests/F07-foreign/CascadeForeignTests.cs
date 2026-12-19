using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class CascadeForeignTests
{
    private const string Later = "fn later() {\n    print(nosuch)\n}\n";

    [Test]
    private static async Task Broken_foreign_declarations_do_not_cascade(CancellationToken cancellationToken)
    {
        const string openBlock = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\nfn main() {\n    print(\"x\")\n}\n";
        const string openParameters = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int\n}\n";
        string missing = DiagnosticCodes.MissingClosingBracket.Code;
        string withLaterError = missing + "," + DiagnosticCodes.UnknownName.Code;
        (string Label, string Source, string Codes, string? RelatedText)[] rows =
        [
            ("open block", openBlock, missing, "{"),
            ("open block with later error", openBlock + Later, withLaterError, null),
            ("open parameter list", openParameters, missing, null),
            ("open parameter list with later error", openParameters + Later, withLaterError, null),
            ("broken generic list", "foreign \"System.Math\" {\n    fn Max<T(a: Int, b: Int) -> Int\n}\n", DiagnosticCodes.UnexpectedToken.Code, null),
            ("call to broken binding", "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int -> Int\n}\nfn main() {\n    print(Max(1))\n}\n", missing, null),
        ];
        foreach (var row in rows)
        {
            CheckedFile file = await BindingKit.CheckAsync(row.Source, cancellationToken).ConfigureAwait(false);
            Diagnostic[] errors = [.. file.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
            Check.Equal(row.Codes, string.Join(",", errors.Select(d => d.Code)), row.Label + ": " + DiagnosticText.Format(errors));
            if (row.RelatedText is string relatedText)
            {
                Check.Equal(relatedText, row.Source.Substring(errors[0].Related[0].Location.Span.Start, 1), row.Label);
            }
        }
    }
}
