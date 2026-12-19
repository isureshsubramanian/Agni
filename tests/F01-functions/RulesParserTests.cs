using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class RulesParserTests
{
    [Test]
    private static Task Trailing_commas_and_declaration_line_boundaries(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "D121 trailing comma is kept in the tree",
                static () =>
                {
                    SyntaxTree tree = ParseValue("[1, 2,]", out SyntaxNode list);
                    NoDiagnostics(tree);
                    Check.Equal(SyntaxKind.ListExpression, list.Kind, "a list");
                    Check.Equal(2, list.ChildNodes().Count(), "two items");
                    Check.Equal(TokenKind.Comma, list.Children[^2].FirstToken.Kind, "the comma before ']' is kept");

                    SyntaxTree call = ParseBody("f(1,)");
                    NoDiagnostics(call);
                    SyntaxNode arguments = call.Root.DescendantNodesAndSelf().First(n => n.Kind == SyntaxKind.ArgumentList);
                    Check.Equal(1, arguments.ChildNodes().Count(n => n.Kind == SyntaxKind.Argument), "one argument");
                    Check.Equal(2, arguments.ChildTokens().Count(t => t.Kind is TokenKind.Comma or TokenKind.CloseParen), "comma and ')'");
                }),
            (
                "D121 a lone comma is still an error",
                static () =>
                {
                    Check.True(ParseBody("let xs = [,]").Diagnostics.Count > 0, "[,] is not a list");
                    Check.True(ParseBody("f(,)").Diagnostics.Count > 0, "f(,) has no argument");
                    Check.True(ParseBody("f(1,,)").Diagnostics.Count > 0, "two commas in a row");
                }),
            (
                "D122 covers tests and use lines",
                static () =>
                {
                    Check.Equal("AGNI1116", Codes(Parse("fn a() {} test \"t\" {\n}\n")));
                    Check.Equal("AGNI1116", Codes(Parse("use a use b\nfn f() {\n}\n")));
                    Check.Equal("AGNI1116,AGNI1116", Codes(Parse("fn a() {} fn b() {} fn c() {}\n")));
                }),
            (
                "D122 declaration after a missing brace is not on the same line",
                static () =>
                {
                    SyntaxTree tree = Parse("fn a() {\n    let x = 1\n\nfn b() {\n}\n");
                    Check.DoesNotContain("AGNI1116", Codes(tree));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "D121 trailing comma is allowed everywhere",
                static () =>
                {
                    string[] texts =
                    [
                        "fn f(a: Int, b: Int,) {\n}\n",
                        "fn main() {\n    f(1, 2,)\n}\n",
                        "fn main() {\n    let xs = [1, 2,]\n}\n",
                        "fn main() {\n    let m = [\"tea\": 4, \"milk\": 2,]\n}\n",
                        "fn f(m: Map<Text, Int,>) {\n}\n",
                        "fn main() {\n    let xs = [\n        1,\n        2,\n    ]\n}\n",
                        "fn main() {\n    f(\n        a: 1,\n        b: 2,\n    )\n}\n",
                    ];
                    foreach (string text in texts)
                    {
                        SyntaxTree tree = Parse(text);
                        NoDiagnostics(tree);
                        RoundTrips(tree);
                    }
                }),
            (
                "D122 two declarations on one line is an error with a safe fix",
                static () =>
                {
                    SyntaxTree tree = Parse("fn a() {\n} fn b() {\n}\n");
                    Check.Equal(DiagnosticCodes.OneDeclarationPerLine.Code, Codes(tree));
                    Diagnostic d = tree.Diagnostics[0];
                    Check.Equal("fn", tree.File.Text.Substring(d.Location.Span.Start, d.Location.Span.Length));
                    Check.True(d.Fixes.Single().IsMachineSafe, "a line break is a safe fix");
                    RoundTrips(tree);
                    FixResult result = FixApplier.Apply(tree.File, tree.Diagnostics);
                    Check.Equal("fn a() {\n}\nfn b() {\n}\n", result.Text, "fixed text");
                    NoDiagnostics(Parse(result.Text));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }
}
