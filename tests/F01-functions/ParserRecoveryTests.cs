using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserRecoveryTests
{
    [Test]
    private static Task Parser_recovery_and_follow_on_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parser syntax recovery", Parser_syntax_recovery),
                ("diagnostics after a syntax or checker error", CascadeTests.Diagnostics_after_a_syntax_or_checker_error),
            ],
            cancellationToken);

    private static Task Parser_syntax_recovery(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Retained syntax", Parser_recovery_and_retained_syntax),
                ("Statement and declaration boundaries", RecoveryTests.Recovery_at_statement_and_declaration_boundaries),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Parser_recovery_and_retained_syntax(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, SyntaxTree> Read, Action<SyntaxTree> Verify)[] parsedSources =
        [
            (
                "Missing close brace ends the block at the next declaration",
                "fn a() {\n    let x = 1\n\nfn b() {\n    return\n}\n",
                Parse,
                static tree =>
                {
                    Check.Equal("AGNI1103", Codes(tree));
                    Check.True(!tree.Diagnostics[0].Fixes[0].IsMachineSafe, "where a } goes is a guess");
                    Check.Equal(2, new FileSyntax(tree.Root).Functions.Count());
                    RoundTrips(tree);
                }),
            (
                "Stray token after a statement is skipped",
                "let x = 1 )\nlet y = 2",
                ParseBody,
                static tree =>
                {
                    Check.Equal("AGNI1101", Codes(tree));
                    Check.Equal(2, Statements(tree).Count(s => s.Kind == SyntaxKind.LetStatement));
                    Check.True(tree.Root.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.SkippedTokens), "skipped node kept");
                    RoundTrips(tree);
                }),
            (
                "Unknown statement start skips the line",
                "=> 3\n) x ]\nlet y = 2",
                ParseBody,
                static tree =>
                {
                    Check.Equal("AGNI1105,AGNI1105", Codes(tree));
                    Check.Equal(SyntaxKind.LetStatement, Statements(tree)[^1].Kind);
                    RoundTrips(tree);
                }),
            (
                "Unfinished file gives diagnostics and keeps every character",
                "fn main() {\n    let x = ",
                Parse,
                static tree =>
                {
                    Check.Equal("AGNI1104,AGNI1103", Codes(tree));
                    RoundTrips(tree);
                    foreach (string text in new[] { "fn", "fn main(", "fn main(a:", "test", "pub", "fn f() -> ", "fn f() { if", "fn f() { \"a {" })
                    {
                        SyntaxTree broken = Parse(text);
                        Check.True(broken.Diagnostics.Count > 0, $"'{text}' has diagnostics");
                        RoundTrips(broken);
                    }
                }),
            (
                "Semicolon is reported once by the lexer",
                "let x = 1;\nlet y = 2",
                ParseBody,
                static tree =>
                {
                    Check.Equal("AGNI1002", Codes(tree));
                    Check.Equal(2, Statements(tree).Count(s => s.Kind == SyntaxKind.LetStatement));
                }),
            (
                "Promises parse and the body still parses",
                "fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n    ensures low <= result\n{\n    return n\n}\n",
                Parse,
                static tree =>
                {
                    Check.Equal(string.Empty, Codes(tree));
                    FunctionSyntax function = new FileSyntax(tree.Root).Functions.Single();
                    Check.Equal(2, function.Promises.Count());
                    Check.Equal(SyntaxKind.ReturnStatement, new BlockSyntax(function.Body).Statements.Single().Kind);
                }),
            (
                "Later declarations are kept as not yet supported",
                "record Product {\n    name: Text\n}\n\npub foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\nfn main() {\n}\n",
                Parse,
                static tree =>
                {
                    Check.Equal("AGNI1108", Codes(tree));
                    Check.Equal(1, new FileSyntax(tree.Root).Functions.Count());
                    RoundTrips(tree);
                }),
        ];
        FunctionRows.Run(
            parsedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "D206 a long run of prefixes is not nesting",
                static async cancellationToken =>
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
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<SyntaxTree> Verify)[] parsedSources =
        [
            (
                "Missing close paren is inserted with a machine safe fix",
                "print(add(1, 2)\nlet y = 3",
                static tree =>
                {
                    Check.Equal("AGNI1103", Codes(tree));
                    Diagnostic missing = tree.Diagnostics[0];
                    Check.True(missing.Fixes[0].IsMachineSafe, "machine-safe");
                    Check.Equal(1, missing.Related.Count);
                    Check.Equal(2, Statements(tree).Count);
                    Check.True(tree.Root.DescendantTokens().Any(t => t.IsMissing && t.Kind == TokenKind.CloseParen), "missing token in the tree");
                    RoundTrips(tree);
                    FixResult repaired = FixApplier.Apply(tree.File, tree.Diagnostics);
                    NoDiagnostics(Parse(repaired.Text));
                }),
            (
                "Match parses as a value and the rest still parses",
                "let a = match x {\n    Some(v) => v\n    None => 0\n}\nlet b = a + 1",
                static tree =>
                {
                    Check.Equal(string.Empty, Codes(tree));
                    List<SyntaxNode> statements = Statements(tree);
                    Check.Equal(2, statements.Count);
                    Check.Equal(SyntaxKind.MatchExpression, new BindingSyntax(statements[0]).Value.Kind);
                    Check.Equal("(a + 1)", Shape(tree, new BindingSyntax(statements[1]).Value));
                    RoundTrips(tree);
                }),
        ];
        FunctionRows.Run(
            parsedSources,
            static row => row.Label,
            static row => row.Verify(ParseBody(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Deep nesting gives a diagnostic not a crash",
                static () =>
                {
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
