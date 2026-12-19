using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class RecoveryTests
{
    private const string LaterFunction = "\nfn main() {\n    let zz: Text = 5\n    print(zz)\n}\n";

    [Test]
    private static Task Recovery_at_statement_and_declaration_boundaries(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "The fix for a missing paren in a header gives a clean file",
                "fn f(a: Int -> Int {\n    return a\n}\n",
                CheckText,
                static file =>
                {
                    string repaired = ApplyParserFixes(file);
                    Check.Equal("fn f(a: Int) -> Int {\n    return a\n}\n", repaired);
                    Accepted(CheckText(repaired));
                }),
            (
                "A missing paren before the brace keeps later functions",
                "fn f(a: Int {\n    print(\"a\")\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "A header line missing its end keeps the body and later functions",
                "fn f(a: Int, b: Int\n    print(\"a\")\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    CheckedFile open = CheckText("fn f(\n    print(\"a\")\n}\n" + LaterFunction);
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(open));
                    RoundTrips(file);
                    RoundTrips(open);
                }),
            (
                "A missing opening paren in a header gives one error",
                "fn f a: Int) {\n    print(\"a\")\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1102,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "A call line missing its paren before another call is a missing paren",
                "fn f() {\n    print(\"a\"\n    print(\"b\")\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    Diagnostic missing = file.AllDiagnostics.First();
                    Check.Equal(2, missing.Location.Start.Line);
                    Check.True(missing.Fixes[0].IsMachineSafe, "the ')' goes at the end of its line");
                    string repaired = ApplyParserFixes(file);
                    Check.Equal("fn f() {\n    print(\"a\")\n    print(\"b\")\n}\n" + LaterFunction, repaired);
                    Check.Equal("AGNI2005", ErrorCodes(CheckText(repaired)));
                    Accepted(CheckText(ApplyParserFixes(CheckText("fn main() {\n    print(\"a\"\n    print(\"b\")\n}\n"))));
                }),
            (
                "A paren left open in an if condition keeps the block",
                "fn f() {\n    let a = 1\n    if (a > 0 {\n        let w: Text = 6\n        print(w)\n    }\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "A missing brace before else if gives one error",
                "fn f() {\n    let a = 1\n    if a > 0 {\n        print(\"a\")\n    else if a < 0 {\n        print(\"b\")\n    }\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "An else in a loop block is still unexpected",
                "fn main() {\n    var i = 0\n    while i < 3 {\n        i += 1\n    else {\n        i += 2\n    }\n}\n",
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1101", ErrorCodes(file).Split(',')[0]);
                }),
            (
                "A text left open keeps later functions",
                "fn f() {\n    print(\"hello)\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1003,AGNI2005", ErrorCodes(file));
                    CheckedFile insert = CheckText("fn f() {\n    let n = 1\n    print(\"n is {n)\n}\n" + LaterFunction);
                    Check.Equal("AGNI1006,AGNI2005", ErrorCodes(insert));
                }),
            (
                "A missing brace in an inner block keeps later functions",
                "fn f() {\n    let a = 1\n    if a > 0 {\n        print(\"a\")\n\n}\n" + LaterFunction,
                CheckText,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "A value on the line after the equals sign belongs to the let",
                "let x =\n    5\nprint(\"{x}\")",
                CheckBody,
                Accepted),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "A missing bracket in an index ends at the line",
                static () =>
                {
                    SyntaxTree tree = ParserKit.ParseBody("let v = xs[0\nprint(v)");
                    Check.Equal("AGNI1103", ParserKit.Codes(tree));
                    Check.Equal(2, ParserKit.Statements(tree).Count);
                    ParserKit.RoundTrips(tree);
                }),
            (
                "A missing bracket in a list ends at the line",
                static () =>
                {
                    SyntaxTree tree = ParserKit.ParseBody("let xs = [1, 2, 3\nprint(\"b\")\nreturn");
                    Check.Equal("AGNI1103", ParserKit.Codes(tree));
                    Check.Equal(3, ParserKit.Statements(tree).Count);
                    ParserKit.RoundTrips(tree);
                }),
            (
                "A bare return after an open paren stays bare",
                static () =>
                {
                    SyntaxTree tree = ParserKit.ParseBody("let n = add(1, 2\nreturn\nprint(\"b\")");
                    Check.Equal("AGNI1103", ParserKit.Codes(tree));
                    List<SyntaxNode> statements = ParserKit.Statements(tree);
                    Check.Equal(3, statements.Count);
                    Check.Equal(SyntaxKind.ReturnStatement, statements[1].Kind);
                    Check.Equal(1, statements[1].Children.Count);
                }),
            (
                "A declaration at the start of a line ends an open paren",
                static () =>
                {
                    LexedFile lexed = Lexer.Lex(new SourceFile("test.agni", "fn f(a: Int\nfn g() {\n}\n"));
                    int fnIndex = lexed.Tokens.ToList().FindLastIndex(t => t.Kind == TokenKind.FnKeyword);
                    Check.Equal(TokenKind.NewLine, lexed.Tokens[fnIndex - 1].Kind);
                    SyntaxTree tree = ParserKit.Parse("fn f(a: Int\nfn g() {\n    let x = 1\n}\n");
                    Check.Equal("AGNI1103", ParserKit.Codes(tree));
                    Check.Equal(2, new FileSyntax(tree.Root).Functions.Count());
                    ParserKit.RoundTrips(tree);
                }),
            (
                "An indented declaration word inside brackets does not end them",
                static () =>
                {
                    LexedFile lexed = Lexer.Lex(new SourceFile("test.agni", "fn f(a: Int,\n    b: Int) {\n}\n"));
                    Check.Equal(0, lexed.Tokens.Count(t => t.Kind == TokenKind.NewLine && t.Span.Start < 20));
                }),
            (
                "A missing comma on an indented continuation line is still a missing comma",
                static () =>
                {
                    SyntaxTree tree = ParserKit.ParseBody("let n = add(1\n        2)");
                    Check.Equal("AGNI1102", ParserKit.Codes(tree));
                    ParserKit.RoundTrips(tree);
                }),
            (
                "A missing comma between parameters is still a missing comma",
                static () =>
                {
                    SyntaxTree tree = ParserKit.Parse("fn f(a: Int b: Int) {\n}\n");
                    Check.Equal("AGNI1102", ParserKit.Codes(tree));
                }),
            (
                "A stray arrow inside a closed parameter list is still unexpected",
                static () =>
                {
                    SyntaxTree tree = ParserKit.Parse("fn f(a: Int -> Int) {\n}\n");
                    Check.Equal("AGNI1101", ParserKit.Codes(tree));
                    ParserKit.RoundTrips(tree);
                }),
            (
                "Every line of many open calls reports its own missing paren",
                static () =>
                {
                    var text = new System.Text.StringBuilder("fn main() {\n");
                    for (int i = 0; i < 5000; i++)
                    {
                        text.Append("    print(\"a\"\n");
                    }

                    SyntaxTree tree = ParserKit.Parse(text.Append("}\n").ToString());
                    Check.Equal(5000, tree.Diagnostics.Count(d => d.Code == DiagnosticCodes.MissingClosingBracket.Code));
                    Check.Equal(5000, tree.Diagnostics.Count);
                    ParserKit.RoundTrips(tree);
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
        (string Label, string Source, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "A missing paren before the arrow keeps later functions",
                "fn f(a: Int -> Int {\n    return a\n}\n" + LaterFunction,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    Check.Equal("zz", LaterErrorName(file));
                    Check.Equal(2, file.Tree.Root.ChildNodes().Count(n => n.Kind == SyntaxKind.FunctionDeclaration));
                    RoundTrips(file);
                }),
            (
                "A missing paren in a call keeps later statements of the function",
                "fn f() {\n    print(\"a\"\n    let w: Text = 6\n    print(w)\n}\n" + LaterFunction,
                static file =>
                {
                    Check.Equal("AGNI1103,AGNI2005,AGNI2005", ErrorCodes(file));
                    RoundTrips(file);
                }),
            (
                "Valid lines inside brackets still continue",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    let n = add(\n        1,\n        2\n    )\n    let m = add(1,\n    2)\n    let k = (n\n        + m)\n    print(\"{n} {m} {k}\")\n}\n",
                static file =>
                {
                    Accepted(file);
                    Accepted(CheckText("fn add(\n    a: Int,\n    b: Int\n) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n}\n"));
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(CheckText(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "A missing brace before else gives one error",
                static () =>
                {
                    string text = "fn f() {\n    let a = 1\n    if a > 0 {\n        print(\"a\")\n    else {\n        let w: Text = 6\n        print(w)\n    }\n}\n";
                    CheckedFile file = CheckText(text);
                    Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
                    Diagnostic missing = file.AllDiagnostics.First();
                    Check.Equal(4, missing.Location.Start.Line);
                    Check.Equal(1, missing.Related.Count);
                    Check.True(!missing.Fixes[0].IsMachineSafe, "where the '}' goes is a guess");
                    TextEdit edit = missing.Fixes[0].Edits.Single();
                    string repaired = file.Tree.File.Text.Remove(edit.Location.Span.Start, edit.Location.Span.Length).Insert(edit.Location.Span.Start, edit.Replacement);
                    Check.Contains("    } else {", repaired);
                    Check.Equal("AGNI2005,AGNI2005", ErrorCodes(CheckText(repaired + LaterFunction)));
                    RoundTrips(file);
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    private static string ErrorCodes(CheckedFile file) =>
        string.Join(",", file.AllDiagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code));

    private static string LaterErrorName(CheckedFile file)
    {
        Diagnostic last = file.AllDiagnostics.Last();
        string text = file.Tree.File.Text;
        int lineStart = text.LastIndexOf('\n', last.Location.Span.Start) + 1;
        int lineEnd = text.IndexOf('\n', last.Location.Span.Start);
        string line = text[lineStart..lineEnd];
        return line.Contains("zz", StringComparison.Ordinal) ? "zz" : line;
    }

    private static string ApplyParserFixes(CheckedFile file)
    {
        FixResult result = FixApplier.Apply(file.Tree.File, file.Tree.Diagnostics);
        Check.True(result.Succeeded && result.AppliedFixes == 1, "one machine-safe fix applies");
        return result.Text;
    }

    private static void RoundTrips(CheckedFile file) => Check.Equal(file.Tree.File.Text, file.Tree.Rebuild(), "rebuilt text");
}
