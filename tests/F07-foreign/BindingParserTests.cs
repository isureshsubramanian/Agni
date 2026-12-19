using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingParserTests
{
    [Test(Smoke = true)]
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

    [Test]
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
    private static async Task A_missing_type_name_is_AGNI1170(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parser.Parse(new SourceFile("t.agni", "foreign {\n    fn Max(a: Int, b: Int) -> Int\n}\n"));
        Check.SameItems([DiagnosticCodes.ForeignNeedsTypeName.Code], tree.Diagnostics.Select(d => d.Code));
        SyntaxTree inserted = Parser.Parse(new SourceFile("t.agni", "foreign \"System.{name}\" {\n}\n"));
        Check.SameItems([DiagnosticCodes.ForeignNeedsTypeName.Code], inserted.Diagnostics.Select(d => d.Code));
    }

    [Test]
    private static async Task Other_lines_inside_a_foreign_block_are_AGNI1171(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parser.Parse(new SourceFile("t.agni", "foreign \"System.Math\" {\n    let x = 1\n    fn Max(a: Int, b: Int) -> Int\n}\n"));
        Check.SameItems([DiagnosticCodes.ForeignOnlyFunctionLines.Code], tree.Diagnostics.Select(d => d.Code));
        Check.Equal(2, tree.Diagnostics[0].Location.Start.Line);
    }

    [Test]
    private static async Task A_binding_with_a_body_is_AGNI1172_and_the_fix_removes_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int {\n        return a\n    }\n}\n";
        SyntaxTree tree = Parser.Parse(new SourceFile("t.agni", text));
        Diagnostic only = tree.Diagnostics.Single();
        Check.Equal(DiagnosticCodes.ForeignFunctionHasBody.Code, only.Code);
        FixResult fixedText = FixApplier.Apply(tree.File, tree.Diagnostics);
        Check.True(fixedText.Succeeded && fixedText.AppliedFixes == 1, "the machine-safe fix applies");
        Check.Equal("foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n", fixedText.Text);
        Check.Equal(0, Parser.Parse(new SourceFile("t.agni", fixedText.Text)).Diagnostics.Count, "the fixed text parses cleanly");
    }
}
