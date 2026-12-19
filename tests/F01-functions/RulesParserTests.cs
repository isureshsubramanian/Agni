using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class RulesParserTests
{
    [Test(Smoke = true)]
    private static async Task D121_trailing_comma_is_allowed_everywhere(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task D121_trailing_comma_is_kept_in_the_tree(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task D121_a_lone_comma_is_still_an_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.True(ParseBody("let xs = [,]").Diagnostics.Count > 0, "[,] is not a list");
        Check.True(ParseBody("f(,)").Diagnostics.Count > 0, "f(,) has no argument");
        Check.True(ParseBody("f(1,,)").Diagnostics.Count > 0, "two commas in a row");
    }

    [Test(Smoke = true)]
    private static async Task D122_two_declarations_on_one_line_is_an_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn a() {\n} fn b() {\n}\n");
        Check.Equal(DiagnosticCodes.OneDeclarationPerLine.Code, Codes(tree));
        Diagnostic d = tree.Diagnostics[0];
        Check.Equal("fn", tree.File.Text.Substring(d.Location.Span.Start, d.Location.Span.Length));
        Check.True(d.Fixes.Single().IsMachineSafe, "a line break is a safe fix");
        RoundTrips(tree);
        FixResult result = FixApplier.Apply(tree.File, tree.Diagnostics);
        Check.Equal("fn a() {\n}\nfn b() {\n}\n", result.Text, "fixed text");
        NoDiagnostics(Parse(result.Text));
    }

    [Test]
    private static async Task D122_covers_tests_and_use_lines(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("AGNI1116", Codes(Parse("fn a() {} test \"t\" {\n}\n")));
        Check.Equal("AGNI1116", Codes(Parse("use a use b\nfn f() {\n}\n")));
        Check.Equal("AGNI1116,AGNI1116", Codes(Parse("fn a() {} fn b() {} fn c() {}\n")));
    }

    [Test]
    private static async Task D122_declaration_after_a_missing_brace_is_not_on_the_same_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn a() {\n    let x = 1\n\nfn b() {\n}\n");
        Check.DoesNotContain("AGNI1116", Codes(tree));
    }
}
