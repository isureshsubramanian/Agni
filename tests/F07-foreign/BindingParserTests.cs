using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingParserTests
{
    [Test(Smoke = true)]
    private static Task Foreign_blocks_parse_and_format(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parsed bindings", A_foreign_block_parses_into_its_bindings),
                ("layout", The_formatter_lays_out_a_foreign_block),
            ],
            cancellationToken);

    private static async Task A_foreign_block_parses_into_its_bindings(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Text, ForeignError>\n    fn Exists(path: Text) -> Bool\n}\n";
        SyntaxTree tree = Parser.Parse(new SourceFile("files.agni", text));
        Check.Equal(0, tree.Diagnostics.Count, "no syntax errors: " + DiagnosticText.Format(tree.Diagnostics));
        Check.Equal(text, tree.Rebuild(), "the tree keeps every character");
        var foreign = new ForeignSyntax(tree.Root.ChildNodes().Single(n => n.Kind == SyntaxKind.ForeignDeclaration));
        Check.Equal("System.IO.File", foreign.TypeNameText);
        Check.SameItems(["ReadAllText", "Exists"], foreign.Bindings.Select(b => tree.TextOf(b.ChildTokens().First(t => t.Kind is TokenKind.Name or TokenKind.TypeName))));
    }

    private static async Task The_formatter_lays_out_a_foreign_block(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string messy = "foreign   \"System.Math\"   {\n\n  fn Max( a:Int,b: Int )->Int\n      fn Sqrt(x: Float) -> Float\n\n}\nfn main() {\n    print(\"{Max(1, 2)}\")\n}\n";
        FormatResult first = Formatter.FormatText(messy);
        Check.True(first.IsFormatted, first.Reason ?? string.Empty);
        Check.Equal(
            "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Sqrt(x: Float) -> Float\n}\n\nfn main() {\n    print(\"{Max(1, 2)}\")\n}\n",
            first.Text);
        Check.Equal(first.Text, Formatter.FormatText(first.Text).Text, "formatting twice changes nothing");
    }

    [Test]
    private static async Task Invalid_foreign_syntax_reports_the_expected_diagnostics(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Code, int? Line, string? FixedText)[] rows =
        [
            ("missing type name", "foreign {\n    fn Max(a: Int, b: Int) -> Int\n}\n", DiagnosticCodes.ForeignNeedsTypeName.Code, null, null),
            ("interpolated type name", "foreign \"System.{name}\" {\n}\n", DiagnosticCodes.ForeignNeedsTypeName.Code, null, null),
            ("nonbinding line", "foreign \"System.Math\" {\n    let x = 1\n    fn Max(a: Int, b: Int) -> Int\n}\n", DiagnosticCodes.ForeignOnlyFunctionLines.Code, 2, null),
            ("binding body", "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int {\n        return a\n    }\n}\n",
                DiagnosticCodes.ForeignFunctionHasBody.Code, null, "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SyntaxTree tree = Parser.Parse(new SourceFile("t.agni", row.Source));
            if (row.FixedText is null)
            {
                Check.SameItems([row.Code], tree.Diagnostics.Select(d => d.Code), row.Label);
                if (row.Line is int line)
                {
                    Check.Equal(line, tree.Diagnostics[0].Location.Start.Line, row.Label);
                }

                continue;
            }

            Check.Equal(1, tree.Diagnostics.Count, row.Label);
            Check.Equal(row.Code, tree.Diagnostics.Single().Code, row.Label);
            FixResult fixedText = FixApplier.Apply(tree.File, tree.Diagnostics);
            Check.True(fixedText.Succeeded && fixedText.AppliedFixes == 1, row.Label + ": the machine-safe fix applies");
            Check.Equal(row.FixedText, fixedText.Text, row.Label);
            Check.Equal(0, Parser.Parse(new SourceFile("t.agni", fixedText.Text)).Diagnostics.Count, row.Label + ": the fixed text parses cleanly");
        }
    }
}
