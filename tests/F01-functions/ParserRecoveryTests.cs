using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserRecoveryTests
{
    [Test(Smoke = true)]
    private static async Task Missing_close_paren_is_inserted_with_a_machine_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("print(add(1, 2)\nlet y = 3");
        Check.Equal("AGNI1103", Codes(tree));
        Diagnostic missing = tree.Diagnostics[0];
        Check.True(missing.Fixes[0].IsMachineSafe, "machine-safe");
        Check.Equal(1, missing.Related.Count);
        Check.Equal(2, Statements(tree).Count);
        Check.True(tree.Root.DescendantTokens().Any(t => t.IsMissing && t.Kind == TokenKind.CloseParen), "missing token in the tree");
        RoundTrips(tree);
        FixResult repaired = FixApplier.Apply(tree.File, tree.Diagnostics);
        NoDiagnostics(Parse(repaired.Text));
    }

    [Test]
    private static async Task Missing_close_brace_ends_the_block_at_the_next_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn a() {\n    let x = 1\n\nfn b() {\n    return\n}\n");
        Check.Equal("AGNI1103", Codes(tree));
        Check.True(!tree.Diagnostics[0].Fixes[0].IsMachineSafe, "where a } goes is a guess");
        Check.Equal(2, new FileSyntax(tree.Root).Functions.Count());
        RoundTrips(tree);
    }

    [Test]
    private static async Task Stray_token_after_a_statement_is_skipped(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let x = 1 )\nlet y = 2");
        Check.Equal("AGNI1101", Codes(tree));
        Check.Equal(2, Statements(tree).Count(s => s.Kind == SyntaxKind.LetStatement));
        Check.True(tree.Root.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.SkippedTokens), "skipped node kept");
        RoundTrips(tree);
    }

    [Test]
    private static async Task Unknown_statement_start_skips_the_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("=> 3\n) x ]\nlet y = 2");
        Check.Equal("AGNI1105,AGNI1105", Codes(tree));
        Check.Equal(SyntaxKind.LetStatement, Statements(tree)[^1].Kind);
        RoundTrips(tree);
    }

    [Test]
    private static async Task Unfinished_file_gives_diagnostics_and_keeps_every_character(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn main() {\n    let x = ");
        Check.Equal("AGNI1104,AGNI1103", Codes(tree));
        RoundTrips(tree);
        foreach (string text in new[] { "fn", "fn main(", "fn main(a:", "test", "pub", "fn f() -> ", "fn f() { if", "fn f() { \"a {" })
        {
            SyntaxTree broken = Parse(text);
            Check.True(broken.Diagnostics.Count > 0, $"'{text}' has diagnostics");
            RoundTrips(broken);
        }
    }

    [Test]
    private static async Task Semicolon_is_reported_once_by_the_lexer(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let x = 1;\nlet y = 2");
        Check.Equal("AGNI1002", Codes(tree));
        Check.Equal(2, Statements(tree).Count(s => s.Kind == SyntaxKind.LetStatement));
    }

    [Test(Smoke = true)]
    private static async Task Match_parses_as_a_value_and_the_rest_still_parses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let a = match x {\n    Some(v) => v\n    None => 0\n}\nlet b = a + 1");
        Check.Equal(string.Empty, Codes(tree));
        List<SyntaxNode> statements = Statements(tree);
        Check.Equal(2, statements.Count);
        Check.Equal(SyntaxKind.MatchExpression, new BindingSyntax(statements[0]).Value.Kind);
        Check.Equal("(a + 1)", Shape(tree, new BindingSyntax(statements[1]).Value));
        RoundTrips(tree);
    }

    [Test]
    private static async Task Promises_are_not_yet_supported_and_the_body_still_parses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n    ensures low <= result\n{\n    return n\n}\n");
        Check.Equal("AGNI1108,AGNI1108", Codes(tree));
        FunctionSyntax function = new FileSyntax(tree.Root).Functions.Single();
        Check.Equal(2, function.Promises.Count());
        Check.Equal(SyntaxKind.ReturnStatement, new BlockSyntax(function.Body).Statements.Single().Kind);
    }

    [Test]
    private static async Task Later_declarations_are_kept_as_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("record Product {\n    name: Text\n}\n\ntype Percent = Int where value >= 0\n\nfn main() {\n}\n");
        Check.Equal("AGNI1108", Codes(tree));
        Check.Equal(1, new FileSyntax(tree.Root).Functions.Count());
        RoundTrips(tree);
    }

    [Test(Smoke = true)]
    private static async Task Deep_nesting_gives_a_diagnostic_not_a_crash(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string parens = new string('(', 20_000) + "1" + new string(')', 20_000);
        SyntaxTree tree = ParseValue(parens, out _);
        Check.Equal("AGNI1109", Codes(tree));
        RoundTrips(tree);

        var blocks = new StringBuilder("fn main() {\n");
        for (int i = 0; i < 5_000; i++)
        {
            blocks.Append("if a {\n");
        }

        for (int i = 0; i < 5_000; i++)
        {
            blocks.Append("}\n");
        }

        blocks.Append("}\nfn after() {\n}\n");
        SyntaxTree deepBlocks = Parse(blocks.ToString());
        Check.Equal("AGNI1109", Codes(deepBlocks));
        Check.Equal(2, new FileSyntax(deepBlocks.Root).Functions.Count());
        RoundTrips(deepBlocks);

        NoDiagnostics(ParseValue(string.Concat(Enumerable.Repeat("- ", 50)) + "1", out _));
    }

    [Test]
    private static async Task D206_a_long_run_of_prefixes_is_not_nesting(CancellationToken cancellationToken)
    {
        string text = string.Concat(Enumerable.Repeat("- ", 10_000)) + "1";
        bool parsed = await DeepWork.RunAsync(
            () =>
            {
                SyntaxTree minus = ParseValue(text, out _);
                NoDiagnostics(minus);
                RoundTrips(minus);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        Check.True(parsed, "parsed");
    }
}
