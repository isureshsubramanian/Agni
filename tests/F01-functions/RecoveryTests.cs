using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class RecoveryTests
{
    private const string LaterFunction = "\nfn main() {\n    let zz: Text = 5\n    print(zz)\n}\n";

    [Test(Smoke = true)]
    private static async Task A_missing_paren_before_the_arrow_keeps_later_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(a: Int -> Int {\n    return a\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        Check.Equal("zz", LaterErrorName(file));
        Check.Equal(2, file.Tree.Root.ChildNodes().Count(n => n.Kind == SyntaxKind.FunctionDeclaration));
        RoundTrips(file);
    }

    [Test]
    private static async Task The_fix_for_a_missing_paren_in_a_header_gives_a_clean_file(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(a: Int -> Int {\n    return a\n}\n");
        string repaired = ApplyParserFixes(file);
        Check.Equal("fn f(a: Int) -> Int {\n    return a\n}\n", repaired);
        Accepted(CheckText(repaired));
    }

    [Test]
    private static async Task A_missing_paren_before_the_brace_keeps_later_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(a: Int {\n    print(\"a\")\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test]
    private static async Task A_header_line_missing_its_end_keeps_the_body_and_later_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(a: Int, b: Int\n    print(\"a\")\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        CheckedFile open = CheckText("fn f(\n    print(\"a\")\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(open));
        RoundTrips(file);
        RoundTrips(open);
    }

    [Test]
    private static async Task A_missing_opening_paren_in_a_header_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f a: Int) {\n    print(\"a\")\n}\n" + LaterFunction);
        Check.Equal("AGNI1102,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test(Smoke = true)]
    private static async Task A_missing_paren_in_a_call_keeps_later_statements_of_the_function(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    print(\"a\"\n    let w: Text = 6\n    print(w)\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test]
    private static async Task A_call_line_missing_its_paren_before_another_call_is_a_missing_paren(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    print(\"a\"\n    print(\"b\")\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        Diagnostic missing = file.AllDiagnostics.First();
        Check.Equal(2, missing.Location.Start.Line);
        Check.True(missing.Fixes[0].IsMachineSafe, "the ')' goes at the end of its line");
        string repaired = ApplyParserFixes(file);
        Check.Equal("fn f() {\n    print(\"a\")\n    print(\"b\")\n}\n" + LaterFunction, repaired);
        Check.Equal("AGNI2005", ErrorCodes(CheckText(repaired)));
        Accepted(CheckText(ApplyParserFixes(CheckText("fn main() {\n    print(\"a\"\n    print(\"b\")\n}\n"))));
    }

    [Test]
    private static async Task A_paren_left_open_in_an_if_condition_keeps_the_block(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    let a = 1\n    if (a > 0 {\n        let w: Text = 6\n        print(w)\n    }\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test(Smoke = true)]
    private static async Task A_missing_brace_before_else_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task A_missing_brace_before_else_if_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    let a = 1\n    if a > 0 {\n        print(\"a\")\n    else if a < 0 {\n        print(\"b\")\n    }\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test]
    private static async Task An_else_in_a_loop_block_is_still_unexpected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn main() {\n    var i = 0\n    while i < 3 {\n        i += 1\n    else {\n        i += 2\n    }\n}\n");
        Check.Equal("AGNI1101", ErrorCodes(file).Split(',')[0]);
    }

    [Test]
    private static async Task A_text_left_open_keeps_later_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    print(\"hello)\n}\n" + LaterFunction);
        Check.Equal("AGNI1003,AGNI2005", ErrorCodes(file));
        CheckedFile insert = CheckText("fn f() {\n    let n = 1\n    print(\"n is {n)\n}\n" + LaterFunction);
        Check.Equal("AGNI1006,AGNI2005", ErrorCodes(insert));
    }

    [Test]
    private static async Task A_missing_brace_in_an_inner_block_keeps_later_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() {\n    let a = 1\n    if a > 0 {\n        print(\"a\")\n\n}\n" + LaterFunction);
        Check.Equal("AGNI1103,AGNI2005", ErrorCodes(file));
        RoundTrips(file);
    }

    [Test]
    private static async Task A_missing_bracket_in_an_index_ends_at_the_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.ParseBody("let v = xs[0\nprint(v)");
        Check.Equal("AGNI1103", ParserKit.Codes(tree));
        Check.Equal(2, ParserKit.Statements(tree).Count);
        ParserKit.RoundTrips(tree);
    }

    [Test]
    private static async Task A_missing_bracket_in_a_list_ends_at_the_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.ParseBody("let xs = [1, 2, 3\nprint(\"b\")\nreturn");
        Check.Equal("AGNI1103", ParserKit.Codes(tree));
        Check.Equal(3, ParserKit.Statements(tree).Count);
        ParserKit.RoundTrips(tree);
    }

    [Test]
    private static async Task A_bare_return_after_an_open_paren_stays_bare(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.ParseBody("let n = add(1, 2\nreturn\nprint(\"b\")");
        Check.Equal("AGNI1103", ParserKit.Codes(tree));
        List<SyntaxNode> statements = ParserKit.Statements(tree);
        Check.Equal(3, statements.Count);
        Check.Equal(SyntaxKind.ReturnStatement, statements[1].Kind);
        Check.Equal(1, statements[1].Children.Count);
    }

    [Test]
    private static async Task A_declaration_at_the_start_of_a_line_ends_an_open_paren(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lexer.Lex(new SourceFile("test.agni", "fn f(a: Int\nfn g() {\n}\n"));
        int fnIndex = lexed.Tokens.ToList().FindLastIndex(t => t.Kind == TokenKind.FnKeyword);
        Check.Equal(TokenKind.NewLine, lexed.Tokens[fnIndex - 1].Kind);
        SyntaxTree tree = ParserKit.Parse("fn f(a: Int\nfn g() {\n    let x = 1\n}\n");
        Check.Equal("AGNI1103", ParserKit.Codes(tree));
        Check.Equal(2, new FileSyntax(tree.Root).Functions.Count());
        ParserKit.RoundTrips(tree);
    }

    [Test]
    private static async Task An_indented_declaration_word_inside_brackets_does_not_end_them(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lexer.Lex(new SourceFile("test.agni", "fn f(a: Int,\n    b: Int) {\n}\n"));
        Check.Equal(0, lexed.Tokens.Count(t => t.Kind == TokenKind.NewLine && t.Span.Start < 20));
    }

    [Test(Smoke = true)]
    private static async Task Valid_lines_inside_brackets_still_continue(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    let n = add(\n        1,\n        2\n    )\n    let m = add(1,\n    2)\n    let k = (n\n        + m)\n    print(\"{n} {m} {k}\")\n}\n"));
        Accepted(CheckText("fn add(\n    a: Int,\n    b: Int\n) -> Int {\n    return a + b\n}\n\nfn main() {\n    print(\"{add(1, 2)}\")\n}\n"));
    }

    [Test]
    private static async Task A_value_on_the_line_after_the_equals_sign_belongs_to_the_let(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("let x =\n    5\nprint(\"{x}\")"));
    }

    [Test]
    private static async Task A_missing_comma_on_an_indented_continuation_line_is_still_a_missing_comma(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.ParseBody("let n = add(1\n        2)");
        Check.Equal("AGNI1102", ParserKit.Codes(tree));
        ParserKit.RoundTrips(tree);
    }

    [Test]
    private static async Task A_missing_comma_between_parameters_is_still_a_missing_comma(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.Parse("fn f(a: Int b: Int) {\n}\n");
        Check.Equal("AGNI1102", ParserKit.Codes(tree));
    }

    [Test]
    private static async Task A_stray_arrow_inside_a_closed_parameter_list_is_still_unexpected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParserKit.Parse("fn f(a: Int -> Int) {\n}\n");
        Check.Equal("AGNI1101", ParserKit.Codes(tree));
        ParserKit.RoundTrips(tree);
    }

    [Test]
    private static async Task Every_line_of_many_open_calls_reports_its_own_missing_paren(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var text = new System.Text.StringBuilder("fn main() {\n");
        for (int i = 0; i < 5000; i++)
        {
            text.Append("    print(\"a\"\n");
        }

        SyntaxTree tree = ParserKit.Parse(text.Append("}\n").ToString());
        Check.Equal(5000, tree.Diagnostics.Count(d => d.Code == DiagnosticCodes.MissingClosingBracket.Code));
        Check.Equal(5000, tree.Diagnostics.Count);
        ParserKit.RoundTrips(tree);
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
