using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerTokenTests
{
    [Test]
    private static Task Lexer_tokens_lines_and_samples(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("lexer token forms and errors", Lexer_token_forms_and_errors),
                ("lexer lines trivia and samples", LexerLineTests.Lexer_lines_trivia_and_samples),
            ],
            cancellationToken);

    private static Task Lexer_token_forms_and_errors(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Keywords and numbers", Tokens_keywords_and_number_spellings),
                ("Text and interpolation", LexerTextTests.Text_tokens_escapes_and_interpolation),
                ("Invalid input", LexerErrorTests.Lexing_and_reporting_invalid_input),
                ("Spelling rules and fixes", RulesLexerTests.Lexer_language_rules_and_fixes),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static Task Tokens_keywords_and_number_spellings(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "Every operator is one token",
                static () =>
                {
                    TokenKind[] operators = [.. Enum.GetValues<TokenKind>().Where(TokenFacts.IsOperatorOrPunctuation)];
                    Check.Equal(36, operators.Length, "operator and punctuation kinds");
                    string source = string.Join(" ", operators.Select(k => TokenFacts.FixedText(k)));
                    LexedFile lexed = Lex(source);
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    Check.SameItems(operators, Real(lexed).Select(t => t.Kind), source);
                }),
            (
                "The longest operator wins without spaces",
                static () =>
                {
                    Check.Equal(
                        "Name LessEqual Name LessLess Name DotDot Name Arrow Name FatArrow Name EqualEqual Name BangEqual Name GreaterGreater Name GreaterEqual Name",
                        Kinds("a<=b<<c..d->e=>f==g!=h>>i>=j"));
                    Check.Equal("Name PlusEqual Name MinusEqual Name StarEqual Name SlashEqual Name PercentEqual Name", Kinds("a+=b-=c*=d/=e%=f"));
                    Check.Equal("DotDot Dot Minus Arrow FatArrow", Kinds("...-->=>"));
                }),
            (
                "Names type names and underscore are separate kinds",
                static () =>
                {
                    Check.Equal(
                        "Name TypeName TypeName Underscore Name Name Name TypeName",
                        Kinds("total_cents Shape Some _ _unused x1 package HTTP2"));
                    Check.Equal("Name Name Name Name Name TypeName", Kinds("fnx iff format result_x values True"));
                }),
            (
                "Whole numbers in every base",
                static () =>
                {
                    Check.Equal(42UL, Single("42", TokenKind.IntegerLiteral).IntegerValue, "42");
                    Check.Equal(1_000_000UL, Single("1_000_000", TokenKind.IntegerLiteral).IntegerValue, "1_000_000");
                    Check.Equal(255UL, Single("0xFF", TokenKind.IntegerLiteral).IntegerValue, "0xFF");
                    Check.Equal(255UL, Single("0xff", TokenKind.IntegerLiteral).IntegerValue, "0xff");
                    Check.Equal(10UL, Single("0b1010", TokenKind.IntegerLiteral).IntegerValue, "0b1010");
                    Check.Equal(0x7fff_ffffUL, Single("0x7fff_ffff", TokenKind.IntegerLiteral).IntegerValue, "0x7fff_ffff");
                    Check.Equal(0UL, Single("0", TokenKind.IntegerLiteral).IntegerValue, "0");
                }),
            (
                "Whole numbers at the 64 bit edge",
                static () =>
                {
                    Check.Equal((ulong)long.MaxValue, Single("9223372036854775807", TokenKind.IntegerLiteral).IntegerValue, "largest Int");
                    Token edge = Single("9223372036854775808", TokenKind.IntegerLiteral);
                    Check.Equal(9223372036854775808UL, edge.IntegerValue, "2^63 is kept for a following minus");
                    Check.True(!edge.IsMalformed, "2^63 is left to the parser");
                    Check.Equal("Minus IntegerLiteral", Kinds("-9223372036854775808"));
                    Check.Equal(9223372036854775808UL, Single("0x8000_0000_0000_0000", TokenKind.IntegerLiteral).IntegerValue, "hex 2^63");

                    foreach (string tooBig in (string[])["9223372036854775809", "18446744073709551616", "99999999999999999999999", "0x8000000000000001", "0xFFFFFFFFFFFFFFFFF"])
                    {
                        LexedFile lexed = Lex(tooBig);
                        OnlyDiagnostic(lexed, DiagnosticCodes.WholeNumberTooBig);
                        Token token = Real(lexed)[0];
                        Check.Equal(TokenKind.IntegerLiteral, token.Kind, tooBig);
                        Check.True(token.IsMalformed, $"{tooBig} is marked malformed");
                    }
                }),
            (
                "Decimal numbers and their values",
                static () =>
                {
                    Check.Equal(3.14, Single("3.14", TokenKind.FloatLiteral).FloatValue, "3.14");
                    Check.Equal(0.5, Single("0.5", TokenKind.FloatLiteral).FloatValue, "0.5");
                    Check.Equal(1500.0, Single("1.5e3", TokenKind.FloatLiteral).FloatValue, "1.5e3");
                    Check.Equal(0.0015, Single("1.5e-3", TokenKind.FloatLiteral).FloatValue, "1.5e-3");
                    Check.Equal(1000.25, Single("1_000.25", TokenKind.FloatLiteral).FloatValue, "1_000.25");
                    LexedFile huge = Lex("1.0e999");
                    OnlyDiagnostic(huge, DiagnosticCodes.DecimalNumberTooBig);
                }),
            (
                "A point after a whole number is not a decimal point",
                static () =>
                {
                    Check.Equal("IntegerLiteral DotDot IntegerLiteral", Kinds("1..21"));
                    Check.Equal("Name OpenBracket IntegerLiteral DotDot Name CloseBracket", Kinds("values[0..i]"));
                    Check.Equal("IntegerLiteral Dot Name OpenParen CloseParen", Kinds("3.round()"));
                    Check.Equal("FloatLiteral Dot Name OpenParen CloseParen", Kinds("2.5.round()"));
                }),
            (
                "Badly written numbers have no guessed fix",
                static () =>
                {
                    foreach (string bad in (string[])["0xFG", "12abc", "0x", "0b102", "1.5e", "0o17"])
                    {
                        LexedFile lexed = Lex(bad);
                        Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MalformedNumber);
                        Check.Equal(0, diagnostic.Fixes.Count, $"fixes for {bad}");
                        Check.Equal(1, Real(lexed).Count, $"{bad} is one token");
                        Check.True(Real(lexed)[0].IsMalformed, $"{bad} is marked malformed");
                    }
                }),
            (
                "Number spellings from other languages get a safe fix",
                static () =>
                {
                    foreach ((string written, string fixedText) in (ValueTuple<string, string>[])[("1e3", "1.0e3"), ("1.5E3", "1.5e3"), ("1.5e+3", "1.5e3"), ("0XFF", "0xFF"), ("0B1", "0b1"), ("2E-1", "2.0e-1")])
                    {
                        LexedFile lexed = Lex($"let x = {written}");
                        Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MalformedNumber);
                        Check.True(diagnostic.Fixes[0].IsMachineSafe, $"fix for {written} is machine-safe");
                        string result = ApplySafeFixes(lexed);
                        Check.Equal($"let x = {fixedText}", result, written);
                        Check.Equal(0, Lex(result).Diagnostics.Count, $"{fixedText} lexes cleanly");
                    }
                }),
            (
                "Misplaced underscores are removed by the fix",
                static () =>
                {
                    foreach ((string written, string fixedText) in (ValueTuple<string, string>[])[("1__000", "1000"), ("1_", "1"), ("0x_FF", "0xFF"), ("1_.5", "1.5"), ("1.5_e3", "1.5e3"), ("1_000_", "1_000")])
                    {
                        LexedFile lexed = Lex(written);
                        Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MisplacedUnderscore);
                        Check.True(diagnostic.Fixes[0].IsMachineSafe, $"fix for {written} is machine-safe");
                        Check.Equal(fixedText, ApplySafeFixes(lexed), written);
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
        (string Label, Action Verify)[] scenarios =
        [
            (
                "Lexer cuts a small function into tokens",
                static () =>
                {
                    LexedFile lexed = Lex("fn double(n: Int) -> Int { return n * 2 }");
                    Check.Equal(
                        "FnKeyword Name OpenParen Name Colon TypeName CloseParen Arrow TypeName OpenBrace ReturnKeyword Name Star IntegerLiteral CloseBrace NewLine EndOfFile",
                        string.Join(" ", lexed.Tokens.Select(t => t.Kind)));
                    Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
                    Check.Equal("double", lexed.TextOf(lexed.Tokens[1]), "name text");
                    Check.Equal(new TextSpan(3, 6), lexed.Tokens[1].Span, "name span");
                    Check.Equal(new TextSpan(3, 6), lexed.Tokens[1].FullSpan, "the space before a name is trailing trivia of fn");
                    Check.Equal(new TextSpan(0, 3), lexed.Tokens[0].FullSpan, "fn keeps its trailing space");
                }),
            (
                "Every reserved word is a keyword and never a name",
                static () =>
                {
                    Check.Equal(43, TokenFacts.ReservedWords.Count, "reserved words (D-18)");
                    Check.Equal(5, TokenFacts.BuiltInNames.Count, "built-in names (D-18)");
                    foreach (string word in TokenFacts.ReservedWords)
                    {
                        Token token = Single(word, TokenFacts.WordKind(word));
                        Check.True(TokenFacts.IsReservedWord(token.Kind), $"{word} is reserved");
                        Check.Equal(word, TokenFacts.FixedText(token.Kind), $"text of {token.Kind}");
                        Check.Equal($"LetKeyword {token.Kind} Equal IntegerLiteral", Kinds($"let {word} = 1"), $"let {word} = 1");
                    }

                    foreach (string word in TokenFacts.BuiltInNames)
                    {
                        Token token = Single(word, TokenFacts.WordKind(word));
                        Check.True(TokenFacts.IsBuiltInName(token.Kind), $"{word} is a built-in name");
                        Check.Equal(word, TokenFacts.FixedText(token.Kind), $"text of {token.Kind}");
                    }

                    int keywordKinds = Enum.GetValues<TokenKind>().Count(TokenFacts.IsKeyword);
                    Check.Equal(48, keywordKinds, "keyword kinds");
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
