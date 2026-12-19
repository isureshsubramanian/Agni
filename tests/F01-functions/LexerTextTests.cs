using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerTextTests
{
    [Test]
    private static async Task Plain_text_is_one_token_with_its_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Token token = Single("\"hello, world\"", TokenKind.TextLiteral);
        Check.Equal("hello, world", token.TextValue, "value");
        Check.Equal(new TextSpan(0, 14), token.Span, "span includes both quotes");
        Check.Equal("a } b", Single("\"a } b\"", TokenKind.TextLiteral).TextValue, "a lone closing brace is plain text");
        Check.Equal(string.Empty, Single("\"\"", TokenKind.TextLiteral).TextValue, "empty text");
    }

    [Test]
    private static async Task Every_escape_is_decoded(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("\"\\\" \\\\ \\n \\t \\{ \\u{1F600} \\u{41} \\u{e9}\"");
        Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
        Check.Equal("\" \\ \n \t { \U0001F600 A \u00e9", Real(lexed)[0].TextValue, "decoded value");
        Check.Equal("{x}", Single("\"\\{x}\"", TokenKind.TextLiteral).TextValue, "an escaped brace opens no hole");
    }

    [Test]
    private static async Task Unknown_escape_is_reported_and_kept(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string escape in (string[])["\\q", "\\r", "\\0", "\\}"])
        {
            LexedFile lexed = Lex($"\"a{escape}b\"");
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.UnknownEscape);
            Check.Equal(new TextSpan(2, 2), diagnostic.Location.Span, $"span of {escape}");
            Check.True(!diagnostic.Fixes[0].IsMachineSafe, "keeping the backslash is only a suggestion");
            Token token = Real(lexed)[0];
            Check.Equal(TokenKind.TextLiteral, token.Kind, "still a text");
            Check.True(token.IsMalformed, "marked malformed");
            Check.Equal($"a{escape}b", token.TextValue, "the raw escape is kept in the value");
        }
    }

    [Test]
    private static async Task Bad_character_numbers_are_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string escape in (string[])["\\u{}", "\\u{110000}", "\\u{D800}", "\\u41", "\\u{1234567}", "\\u{41", "\\u{4G}"])
        {
            LexedFile lexed = Lex($"\"{escape}\"");
            OnlyDiagnostic(lexed, DiagnosticCodes.BadCharacterEscape);
            Check.Equal(1, Real(lexed).Count, $"{escape} stays inside one text");
            Check.True(Real(lexed)[0].IsMalformed, $"{escape} marks the text malformed");
        }
    }

    [Test(Smoke = true)]
    private static async Task Inserted_value_splits_the_text_into_parts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("\"total {a + b} cents\"");
        Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
        List<Token> tokens = Real(lexed);
        Check.SameItems(
            [TokenKind.TextStart, TokenKind.Name, TokenKind.Plus, TokenKind.Name, TokenKind.TextEnd],
            tokens.Select(t => t.Kind));
        Check.Equal("total ", tokens[0].TextValue, "start value");
        Check.Equal("\"total {", lexed.TextOf(tokens[0]), "start text");
        Check.Equal(" cents", tokens[4].TextValue, "end value");
        Check.Equal("} cents\"", lexed.TextOf(tokens[4]), "end text");
    }

    [Test]
    private static async Task Several_inserted_values_use_middle_parts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("\"{a} and {b}\"");
        List<Token> tokens = Real(lexed);
        Check.SameItems(
            [TokenKind.TextStart, TokenKind.Name, TokenKind.TextMiddle, TokenKind.Name, TokenKind.TextEnd],
            tokens.Select(t => t.Kind));
        Check.SameItems([string.Empty, null, " and ", null, string.Empty], tokens.Select(t => t.TextValue));
        Check.Equal("} and {", lexed.TextOf(tokens[2]), "middle text");
    }

    [Test]
    private static async Task Inserted_values_nest_and_may_hold_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "TextStart Name OpenParen TextStart Name TextEnd CloseParen TextEnd",
            Kinds("\"a {f(\"b {c}\")} d\""));
        Check.Equal(
            "TextStart Name OpenParen TextLiteral CloseParen TextMiddle IntegerLiteral TextEnd",
            Kinds("\"{g(\"x\")}-{1}\""));
        LexedFile lexed = Lex("\"a {f(\"b {c}\")} d\"");
        Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
        RoundTrips(lexed);
    }

    [Test]
    private static async Task Braces_inside_an_inserted_value_are_counted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "TextStart IfKeyword Name OpenBrace IntegerLiteral CloseBrace ElseKeyword OpenBrace IntegerLiteral CloseBrace TextEnd",
            Kinds("\"{if c { 1 } else { 2 }}\""));
    }

    [Test(Smoke = true)]
    private static async Task Text_not_closed_gets_a_safe_fix_and_the_next_line_still_lexes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("let a = \"abc\nlet b = 1");
        Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.TextNotClosed);
        Check.Equal(new TextSpan(8, 4), diagnostic.Location.Span, "span");
        Check.True(diagnostic.Fixes[0].IsMachineSafe, "machine-safe");
        Check.Equal(
            "LetKeyword Name Equal TextLiteral NewLine LetKeyword Name Equal IntegerLiteral NewLine",
            Kinds(lexed.File.Text, withNewLines: true));
        Check.Equal("let a = \"abc\"\nlet b = 1", ApplySafeFixes(lexed), "fixed text");
        RoundTrips(lexed);

        LexedFile afterHole = Lex("let a = \"x {n} y");
        OnlyDiagnostic(afterHole, DiagnosticCodes.TextNotClosed);
        Check.Equal("let a = \"x {n} y\"", ApplySafeFixes(afterHole), "fix after an inserted value");
    }

    [Test]
    private static async Task Inserted_value_not_closed_ends_at_the_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string line in (string[])["let a = \"a {x", "let a = \"a {f(x", "let a = \"a {"])
        {
            LexedFile lexed = Lex(line + "\nlet b = 1\n");
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.TextInsertNotClosed);
            Check.True(!diagnostic.Fixes[0].IsMachineSafe, "closing guesses intent");
            Check.Equal(new TextSpan(8, line.Length - 8), diagnostic.Location.Span, $"span for {line}");
            string kinds = Kinds(lexed.File.Text, withNewLines: true);
            Check.Contains("NewLine LetKeyword Name Equal IntegerLiteral NewLine", kinds);
            Check.True(Real(lexed).First(t => t.Kind == TokenKind.TextStart).IsMalformed, "the text start is malformed");
            RoundTrips(lexed);
        }
    }
}
