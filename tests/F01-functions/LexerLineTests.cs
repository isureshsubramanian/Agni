using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerLineTests
{
    private static int NewLines(string text) => Lex(text).Tokens.Count(t => t.Kind == TokenKind.NewLine);

    [Test]
    private static Task Lexer_lines_trivia_and_samples(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Lines and trivia", Line_ends_continuations_and_trivia),
                ("Model C samples", LexerSampleTests.Model_c_lexing),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static Task Line_ends_continuations_and_trivia(CancellationToken cancellationToken)
    {
        (string Label, (string Source, int Expected, string Detail)[] Lines)[] lineCounts =
        [
            (
                "Blank lines and comment lines give no extra statement ends",
                [
                    ("let a = 1\n\n\n// note\n   // another\nlet b = 2\n\n", 2, "two statements"),
                    ("\n\n// only a comment\n", 0, "a file with no tokens"),
                ]),
        ];
        FunctionRows.Run(
            lineCounts,
            static row => row.Label,
            static row =>
        {
            foreach ((string source, int expected, string detail) in row.Lines)
            {
                Check.Equal(expected, NewLines(source), detail);
            }
        },
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Lines continue inside round and square brackets",
                static () =>
                {
                    Check.Equal(
                        "LetKeyword Name Equal OpenBracket TypeName OpenParen Name Colon FloatLiteral CloseParen Comma TypeName OpenParen Name Colon FloatLiteral CloseParen CloseBracket NewLine",
                        Kinds("let shapes = [\n    Circle(radius: 1.0),\n    Square(side: 2.0)\n]\n", withNewLines: true));
                    Check.Equal(1, NewLines("report(\n    products,\n    \"tea\"\n)\n"), "a call over several lines");
                    Check.Equal(1, NewLines("let x = (1\n+ 2\n)\n"), "an operator at the start of a line inside brackets");
                }),
            (
                "Lines inside braces keep their ends even within brackets",
                static () =>
                {
                    Check.Equal(3, NewLines("fn f() {\n    let a = 1\n    return a\n}\n"), "a block body; a line ending in { needs no end");
                    Check.Equal(
                        "Name OpenParen MatchKeyword Name OpenBrace IntegerLiteral FatArrow Name NewLine CloseBrace CloseParen NewLine",
                        Kinds("f(match x {\n1 => a\n})\n", withNewLines: true));
                }),
            (
                "A line ending in an operator or comma continues",
                static () =>
                {
                    foreach (string join in (string[])["+", "-", "*", "/", "%", "==", "!=", "<", "<=", ">=", "&", "|", "^", "<<", "..", "=", "+=", "and", "or", ",", ".", "->", "=>", ":"])
                    {
                        Check.Equal(1, NewLines($"let a = b {join}\n    c\n"), $"line ending in {join}");
                    }

                    Check.Equal(1, NewLines("let ok = not\n    done\n"), "line ending in not");
                    Check.Equal(1, NewLines("ensures low <= result and\n    result <= high\n"), "promise over two lines");
                }),
            (
                "A line starting with a joining word continues the line before",
                static () =>
                {
                    string clamp = "pub fn clamp(n: Int) -> Int\n    requires n >= 0\n    ensures result >= 0\n{\n    return n\n}\n";
                    Check.Equal(
                        "PubKeyword FnKeyword Name OpenParen Name Colon TypeName CloseParen Arrow TypeName RequiresKeyword Name GreaterEqual IntegerLiteral EnsuresKeyword ResultKeyword GreaterEqual IntegerLiteral OpenBrace ReturnKeyword Name NewLine CloseBrace NewLine",
                        Kinds(clamp, withNewLines: true));
                    Check.Equal(2, NewLines("while i < n\n    invariant i >= 0\n    decreases n - i\n{\n    i += 1\n}\n"), "loop promises");
                    Check.Equal(3, NewLines("if a {\n    b()\n}\nelse {\n    c()\n}\n"), "else on its own line");
                    Check.Equal(1, NewLines("let n = values\n    .length\n"), "a line starting with a dot");
                    Check.Equal(2, NewLines("let n = 1\n// comment\n.length\nlet m = 2\n"), "a comment line between does not matter");
                }),
            (
                "An else arm in a match starts its own line",
                static () =>
                {
                    Check.Equal(
                        "MatchKeyword Name OpenBrace IntegerLiteral FatArrow Name NewLine ElseKeyword FatArrow Name NewLine CloseBrace NewLine",
                        Kinds("match x {\n    1 => a\n    else => b\n}\n", withNewLines: true));
                }),
            (
                "A line ending in a question mark ends the statement",
                static () =>
                {
                    Check.Equal(2, NewLines("let a = price(first)?\nlet b = 2\n"), "passing a failure on");
                    Check.Equal(2, NewLines("let a: Int?\nlet b = 2\n"), "a type that may be absent");
                    Check.Equal(2, NewLines("calc {\n    ?\n}\n"), "a hole alone on a line");
                    Check.True(Lex("let a = f()?\nlet b = 2\n").Tokens.All(t => !t.IsTentative), "never tentative after ?");
                }),
            (
                "Comments and spaces are trivia and rebuild the text",
                static () =>
                {
                    string text = "\u002F\u002F heading \"quoted\" {not a hole}\nfn main() {   \t\n    let a = 1 // the first\n\n    print(\"{a}\") // end\n}";
                    LexedFile lexed = Lex(text);
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    RoundTrips(lexed);
                    Token fn = Real(lexed)[0];
                    Check.SameItems([TriviaKind.Comment, TriviaKind.LineBreak], lexed.LeadingTrivia(fn).Select(p => p.Kind), "leading trivia of fn");
                    Token one = Real(lexed).First(t => t.Kind == TokenKind.IntegerLiteral);
                    Check.SameItems(
                        [TriviaKind.Whitespace, TriviaKind.Comment, TriviaKind.LineBreak],
                        lexed.TrailingTrivia(one).Select(p => p.Kind),
                        "trailing trivia runs to the first line break");
                    Check.True(one.EndsLine, "1 ends its line");
                    Token print = Real(lexed).First(t => lexed.TextOf(t) == "print");
                    Check.SameItems([TriviaKind.LineBreak, TriviaKind.Whitespace], lexed.LeadingTrivia(print).Select(p => p.Kind), "blank line and indent lead print");
                    Check.Equal(TokenKind.EndOfFile, lexed.Tokens[^1].Kind, "end of file");
                }),
            (
                "Windows line ends give the same tokens",
                static () =>
                {
                    string unix = "fn main() {\n    let a = [\n        1,\n        2\n    ] // list\n    print(a)\n}\n";
                    string windows = unix.Replace("\n", "\r\n", StringComparison.Ordinal);
                    Check.Equal(Kinds(unix, withNewLines: true), Kinds(windows, withNewLines: true), "kinds");
                    LexedFile lexed = Lex(windows);
                    RoundTrips(lexed);
                    Token end = lexed.Tokens.First(t => t.Kind == TokenKind.NewLine);
                    Check.Equal('\r', windows[end.Span.Start], "the NewLine sits at the carriage return");
                    Check.Equal(2, NewLines("let a = 1\rlet b = 2"), "a lone carriage return also ends a line");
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
        (string Label, string Source, Action<LexedFile> Verify)[] lexedSources =
        [
            (
                "A line end ends a statement",
                "let a = 1\nlet b = 2\n",
                static lexed =>
                {
                    Check.Equal(
                        "LetKeyword Name Equal IntegerLiteral NewLine LetKeyword Name Equal IntegerLiteral NewLine",
                        Kinds(lexed.File.Text, withNewLines: true));
                    Token first = lexed.Tokens.First(t => t.Kind == TokenKind.NewLine);
                    Check.Equal(new TextSpan(9, 0), first.Span, "the NewLine sits at the line break and has no width");
                    Check.True(lexed.Tokens.All(t => !t.IsTentative), "no tentative marks");
                    Check.Equal(1, NewLines("let a = 1"), "the end of the file ends the last statement");
                }),
            (
                "A line ending in a closing angle gets a tentative statement end",
                "record Inventory {\n    counts: Map<Text, Int>\n    names: List<List<Text>>\n}\n",
                static type =>
                {
                    List<Token> ends = [.. type.Tokens.Where(t => t.Kind == TokenKind.NewLine)];
                    Check.SameItems([true, true, false], ends.Select(t => t.IsTentative), "type closings are tentative");
                    Check.Equal(TokenMarks.Tentative, ends[0].Marks, "the mark");

                    LexedFile comparison = Lex("let big = a >\n    b\nlet c = x >>\n    2\n");
                    Check.SameItems(
                        [TokenKind.Greater, TokenKind.NewLine, TokenKind.Name, TokenKind.NewLine],
                        comparison.Tokens.Skip(4).Take(4).Select(t => t.Kind),
                        "a comparison split after > still gets a NewLine");
                    Check.SameItems([true, false, true, false], comparison.Tokens.Where(t => t.Kind == TokenKind.NewLine).Select(t => t.IsTentative), "comparison marks");

                    Check.Equal(1, NewLines("let a = f(b >\n    c)\n"), "inside brackets there is no NewLine at all");
                    Check.Equal(
                        "FnKeyword Name OpenParen CloseParen Arrow TypeName Less TypeName Greater RequiresKeyword Name OpenBrace CloseBrace NewLine",
                        Kinds("fn f() -> List<Int>\n    requires ok\n{ }\n", withNewLines: true));
                }),
        ];
        FunctionRows.Run(
            lexedSources,
            static row => row.Label,
            static row => row.Verify(Lex(row.Source)),
            cancellationToken);

        return Task.CompletedTask;
    }
}
