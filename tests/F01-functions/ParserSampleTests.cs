using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserSampleTests
{
    [Test(Smoke = true)]
    private static async Task Every_sample_rebuilds_to_the_exact_text(CancellationToken cancellationToken)
    {
        foreach (string name in SampleNames)
        {
            string text = await SampleAsync(name, cancellationToken);
            SyntaxTree tree = Parser.Parse(new SourceFile(name + ".agni", text));
            Check.Equal(text, tree.Rebuild(), name);
            string crlf = text.Replace("\n", "\r\n", StringComparison.Ordinal);
            Check.Equal(crlf, Parser.Parse(new SourceFile(name + ".agni", crlf)).Rebuild(), name + " with CRLF");
        }
    }

    [Test]
    private static async Task Fizz_sample_parses_without_diagnostics(CancellationToken cancellationToken)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("fizz.agni", await SampleAsync("fizz", cancellationToken)));
        NoDiagnostics(tree);
        var file = new FileSyntax(tree.Root);
        Check.SameItems(["fizz", "main"], file.Functions.Select(f => tree.TextOf(f.Name)));
        Check.Equal(2, file.Tests.Count());
    }

    [Test]
    private static async Task Later_feature_samples_report_only_not_yet_supported(CancellationToken cancellationToken)
    {
        foreach (string name in SampleNames)
        {
            SyntaxTree tree = Parser.Parse(new SourceFile(name + ".agni", await SampleAsync(name, cancellationToken)));
            foreach (Diagnostic diagnostic in tree.Diagnostics)
            {
                Check.Equal("AGNI1108", diagnostic.Code, $"{name}: {DiagnosticText.Format(diagnostic)}");
            }
        }
    }

    [Test]
    private static async Task Cursor_finds_parents_and_the_node_at_a_position(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let x = a + b * c");
        int offset = tree.File.Text.IndexOf('c', StringComparison.Ordinal);
        SyntaxCursor deepest = tree.RootCursor.DeepestNodeAt(offset);
        Check.Equal(SyntaxKind.NameExpression, deepest.Kind);
        Check.SameItems(
            [SyntaxKind.BinaryExpression, SyntaxKind.BinaryExpression, SyntaxKind.LetStatement, SyntaxKind.Block, SyntaxKind.FunctionDeclaration, SyntaxKind.File],
            deepest.Ancestors().Select(a => a.Kind));
        Check.Contains("(LetStatement let x = (BinaryExpression", tree.Dump());
    }
}
