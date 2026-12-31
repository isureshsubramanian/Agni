using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerTextTests
{
    internal static Task Text_tokens_escapes_and_interpolation(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<LexedFile> Verify)[] lexedSources =
        [
            (
                "Every escape is decoded",
                "\"\\\" \\\\ \\n \\t \\{ \\u{1F600} \\u{41} \\u{e9}\"",
                static lexed =>
                {
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    Check.Equal("\" \\ \n \t { \U0001F600 A \u00e9", Real(lexed)[0].TextValue, "decoded value");
                    Check.Equal("{x}", Single("\"\\{x}\"", TokenKind.TextLiteral).TextValue, "an escaped brace opens no hole");
                }),
            (
                "Several inserted values use middle parts",
                "\"{a} and {b}\"",
                static lexed =>
                {
                    List<Token> tokens = Real(lexed);
                    Check.SameItems(
                        [TokenKind.TextStart, TokenKind.Name, TokenKind.TextMiddle, TokenKind.Name, TokenKind.TextEnd],
                        tokens.Select(t => t.Kind));
                    Check.SameItems([string.Empty, null, " and ", null, string.Empty], tokens.Select(t => t.TextValue));
                    Check.Equal("} and {", lexed.TextOf(tokens[2]), "middle text");
                }),
        ];
        FunctionRows.Run(
            lexedSources,
            static row => row.Label,
            static row => row.Verify(Lex(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Plain text is one token with its value",
                static () =>
                {
                    Token token = Single("\"hello, world\"", TokenKind.TextLiteral);
                    Check.Equal("hello, world", token.TextValue, "value");
                    Check.Equal(new TextSpan(0, 14), token.Span, "span includes both quotes");
                    Check.Equal("a } b", Single("\"a } b\"", TokenKind.TextLiteral).TextValue, "a lone closing brace is plain text");
                    Check.Equal(string.Empty, Single("\"\"", TokenKind.TextLiteral).TextValue, "empty text");
                }),
            (
                "Hidden characters are refused and joining characters are kept",
                static () =>
                {
                    foreach (string text in (string[])[
                        "tab\there", "\u0BB5\u0BA3\u0B95\u0BCD\u0B95\u0BAE\u0BCD", "\u0928\u092E\u0938\u094D\u0924\u0947", "\u0915\u094D\u200D\u0937", "\u0645\u06CC\u200C\u062E",
                        "\u2764\uFE0F\u200D\U0001F525", "\U0001F468\U0001F3FD\u200D\U0001F469\u200D\U0001F467", "1\uFE0F\u20E3", "\u845B\U000E0100", "\u200F\u05E9\u05DC\u05D5\u05DD",
                        "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F",
                    ])
                    {
                        Check.Equal(0, Lex("// " + text + "\n\"" + text + "\"").Diagnostics.Count, "allowed: " + text);
                    }

                    foreach ((string text, int count) in ((string, int)[])[
                        ("a\u200Bb", 1), ("a\u202Eb\u202C", 2), ("a\U000E0041\U000E0042\U000E007F", 3), ("a\u200Db", 1), ("\u0915\u200C\u200C", 1),
                        ("\u2764\uFE0F\uFE01", 1), ("a\u0007", 1), ("\u3164", 1), ("a\u200Fb", 1), ("a\u2028b", 1), ("a\uFEFF\u00AD", 2), ("\U0001F3F4\U000E0041", 1),
                    ])
                    {
                        foreach (string source in (string[])["// " + text, "\"" + text + "\"", "\"{1}" + text + "\""])
                        {
                            Diagnostic found = Lex(source).Diagnostics.Single();
                            Check.Equal(DiagnosticCodes.HiddenCharacter.Code, found.Code, source);
                            Check.Contains($" has {count} hidden character", found.Message);
                            Check.Contains(count == 1 ? "). Delete it." : "). Delete them.", found.Message);
                        }
                    }

                    SuggestedFix fix = Lex("// pay\u200B Ana\u202E now").Diagnostics.Single().Fixes.Single();
                    Check.Equal(" Ana", fix.Edits.Single().Replacement, "the fix keeps what a reader sees");
                }),
            (
                "Unknown escape is reported and kept",
                static () =>
                {
                    foreach (string escape in (string[])["\\q", "\\r", "\\0"])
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
                }),
            (
                "Bad character numbers are reported",
                static () =>
                {
                    foreach (string escape in (string[])["\\u{}", "\\u{110000}", "\\u{D800}", "\\u41", "\\u{1234567}", "\\u{41", "\\u{4G}"])
                    {
                        LexedFile lexed = Lex($"\"{escape}\"");
                        OnlyDiagnostic(lexed, DiagnosticCodes.BadCharacterEscape);
                        Check.Equal(1, Real(lexed).Count, $"{escape} stays inside one text");
                        Check.True(Real(lexed)[0].IsMalformed, $"{escape} marks the text malformed");
                    }
                }),
            (
                "Inserted values nest and may hold text",
                static () =>
                {
                    Check.Equal(
                        "TextStart Name OpenParen TextStart Name TextEnd CloseParen TextEnd",
                        Kinds("\"a {f(\"b {c}\")} d\""));
                    Check.Equal(
                        "TextStart Name OpenParen TextLiteral CloseParen TextMiddle IntegerLiteral TextEnd",
                        Kinds("\"{g(\"x\")}-{1}\""));
                    LexedFile lexed = Lex("\"a {f(\"b {c}\")} d\"");
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    RoundTrips(lexed);
                }),
            (
                "Braces inside an inserted value are counted",
                static () =>
                {
                    Check.Equal(
                        "TextStart IfKeyword Name OpenBrace IntegerLiteral CloseBrace ElseKeyword OpenBrace IntegerLiteral CloseBrace TextEnd",
                        Kinds("\"{if c { 1 } else { 2 }}\""));
                }),
            (
                "Inserted value not closed ends at the line",
                static () =>
                {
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
                "Inserted value splits the text into parts",
                "\"total {a + b} cents\"",
                static lexed =>
                {
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    List<Token> tokens = Real(lexed);
                    Check.SameItems(
                        [TokenKind.TextStart, TokenKind.Name, TokenKind.Plus, TokenKind.Name, TokenKind.TextEnd],
                        tokens.Select(t => t.Kind));
                    Check.Equal("total ", tokens[0].TextValue, "start value");
                    Check.Equal("\"total {", lexed.TextOf(tokens[0]), "start text");
                    Check.Equal(" cents", tokens[4].TextValue, "end value");
                    Check.Equal("} cents\"", lexed.TextOf(tokens[4]), "end text");
                }),
            (
                "Text not closed gets a safe fix and the next line still lexes",
                "let a = \"abc\nlet b = 1",
                static lexed =>
                {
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
