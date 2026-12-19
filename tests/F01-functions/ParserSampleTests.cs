using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserSampleTests
{
    [Test]
    private static async Task Sample_round_trips_diagnostics_and_cursor_positions(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Fizz sample parses without diagnostics",
                "fizz",
                static async (input, cancellationToken) =>
                {
                    SyntaxTree tree = Parser.Parse(new SourceFile("fizz.agni", await SampleAsync(input, cancellationToken)));
                    NoDiagnostics(tree);
                    var file = new FileSyntax(tree.Root);
                    Check.SameItems(["fizz", "main"], file.Functions.Select(f => tree.TextOf(f.Name)));
                    Check.Equal(2, file.Tests.Count());
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Later feature samples report only not yet supported",
                static async cancellationToken =>
                {
                    foreach (string name in SampleNames)
                    {
                        SyntaxTree tree = Parser.Parse(new SourceFile(name + ".agni", await SampleAsync(name, cancellationToken)));
                        foreach (Diagnostic diagnostic in tree.Diagnostics)
                        {
                            Check.Equal("AGNI1108", diagnostic.Code, $"{name}: {DiagnosticText.Format(diagnostic)}");
                        }
                    }
                }),
            (
                "Cursor finds parents and the node at a position",
                static (_) =>
                {
                    SyntaxTree tree = ParseBody("let x = a + b * c");
                    int offset = tree.File.Text.IndexOf('c', StringComparison.Ordinal);
                    SyntaxCursor deepest = tree.RootCursor.DeepestNodeAt(offset);
                    Check.Equal(SyntaxKind.NameExpression, deepest.Kind);
                    Check.SameItems(
                        [SyntaxKind.BinaryExpression, SyntaxKind.BinaryExpression, SyntaxKind.LetStatement, SyntaxKind.Block, SyntaxKind.FunctionDeclaration, SyntaxKind.File],
                        deepest.Ancestors().Select(a => a.Kind));
                    Check.Contains("(LetStatement let x = (BinaryExpression", tree.Dump());
                    return Task.CompletedTask;
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Every sample rebuilds to the exact text",
                static async cancellationToken =>
                {
                    foreach (string name in SampleNames)
                    {
                        string text = await SampleAsync(name, cancellationToken);
                        SyntaxTree tree = Parser.Parse(new SourceFile(name + ".agni", text));
                        Check.Equal(text, tree.Rebuild(), name);
                        string crlf = text.Replace("\n", "\r\n", StringComparison.Ordinal);
                        Check.Equal(crlf, Parser.Parse(new SourceFile(name + ".agni", crlf)).Rebuild(), name + " with CRLF");
                    }
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
