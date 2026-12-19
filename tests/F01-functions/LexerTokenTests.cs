using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerTokenTests
{
    [Test(Smoke = true)]
    private static async Task Lexer_cuts_a_small_function_into_tokens(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("fn double(n: Int) -> Int { return n * 2 }");
        Check.Equal(
            "FnKeyword Name OpenParen Name Colon TypeName CloseParen Arrow TypeName OpenBrace ReturnKeyword Name Star IntegerLiteral CloseBrace NewLine EndOfFile",
            string.Join(" ", lexed.Tokens.Select(t => t.Kind)));
        Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
        Check.Equal("double", lexed.TextOf(lexed.Tokens[1]), "name text");
        Check.Equal(new TextSpan(3, 6), lexed.Tokens[1].Span, "name span");
        Check.Equal(new TextSpan(3, 6), lexed.Tokens[1].FullSpan, "the space before a name is trailing trivia of fn");
        Check.Equal(new TextSpan(0, 3), lexed.Tokens[0].FullSpan, "fn keeps its trailing space");
    }

    [Test]
    private static async Task Every_operator_is_one_token(CancellationToken cancellationToken)
    {
        await Task.Yield();
        TokenKind[] operators = [.. Enum.GetValues<TokenKind>().Where(TokenFacts.IsOperatorOrPunctuation)];
        Check.Equal(36, operators.Length, "operator and punctuation kinds");
        string source = string.Join(" ", operators.Select(k => TokenFacts.FixedText(k)));
        LexedFile lexed = Lex(source);
        Check.Equal(0, lexed.Diagnostics.Count, "diagnostics");
        Check.SameItems(operators, Real(lexed).Select(t => t.Kind), source);
    }

    [Test]
    private static async Task The_longest_operator_wins_without_spaces(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "Name LessEqual Name LessLess Name DotDot Name Arrow Name FatArrow Name EqualEqual Name BangEqual Name GreaterGreater Name GreaterEqual Name",
            Kinds("a<=b<<c..d->e=>f==g!=h>>i>=j"));
        Check.Equal("Name PlusEqual Name MinusEqual Name StarEqual Name SlashEqual Name PercentEqual Name", Kinds("a+=b-=c*=d/=e%=f"));
        Check.Equal("DotDot Dot Minus Arrow FatArrow", Kinds("...-->=>"));
    }

    [Test(Smoke = true)]
    private static async Task Every_reserved_word_is_a_keyword_and_never_a_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task Names_type_names_and_underscore_are_separate_kinds(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "Name TypeName TypeName Underscore Name Name Name TypeName",
            Kinds("total_cents Shape Some _ _unused x1 package HTTP2"));
        Check.Equal("Name Name Name Name Name TypeName", Kinds("fnx iff format result_x values True"));
    }

    [Test]
    private static async Task Whole_numbers_in_every_base(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(42UL, Single("42", TokenKind.IntegerLiteral).IntegerValue, "42");
        Check.Equal(1_000_000UL, Single("1_000_000", TokenKind.IntegerLiteral).IntegerValue, "1_000_000");
        Check.Equal(255UL, Single("0xFF", TokenKind.IntegerLiteral).IntegerValue, "0xFF");
        Check.Equal(255UL, Single("0xff", TokenKind.IntegerLiteral).IntegerValue, "0xff");
        Check.Equal(10UL, Single("0b1010", TokenKind.IntegerLiteral).IntegerValue, "0b1010");
        Check.Equal(0x7fff_ffffUL, Single("0x7fff_ffff", TokenKind.IntegerLiteral).IntegerValue, "0x7fff_ffff");
        Check.Equal(0UL, Single("0", TokenKind.IntegerLiteral).IntegerValue, "0");
    }

    [Test]
    private static async Task Whole_numbers_at_the_64_bit_edge(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task Decimal_numbers_and_their_values(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(3.14, Single("3.14", TokenKind.FloatLiteral).FloatValue, "3.14");
        Check.Equal(0.5, Single("0.5", TokenKind.FloatLiteral).FloatValue, "0.5");
        Check.Equal(1500.0, Single("1.5e3", TokenKind.FloatLiteral).FloatValue, "1.5e3");
        Check.Equal(0.0015, Single("1.5e-3", TokenKind.FloatLiteral).FloatValue, "1.5e-3");
        Check.Equal(1000.25, Single("1_000.25", TokenKind.FloatLiteral).FloatValue, "1_000.25");
        LexedFile huge = Lex("1.0e999");
        OnlyDiagnostic(huge, DiagnosticCodes.DecimalNumberTooBig);
    }

    [Test]
    private static async Task A_point_after_a_whole_number_is_not_a_decimal_point(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("IntegerLiteral DotDot IntegerLiteral", Kinds("1..21"));
        Check.Equal("Name OpenBracket IntegerLiteral DotDot Name CloseBracket", Kinds("values[0..i]"));
        Check.Equal("IntegerLiteral Dot Name OpenParen CloseParen", Kinds("3.round()"));
        Check.Equal("FloatLiteral Dot Name OpenParen CloseParen", Kinds("2.5.round()"));
    }

    [Test]
    private static async Task Badly_written_numbers_have_no_guessed_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string bad in (string[])["0xFG", "12abc", "0x", "0b102", "1.5e", "0o17"])
        {
            LexedFile lexed = Lex(bad);
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MalformedNumber);
            Check.Equal(0, diagnostic.Fixes.Count, $"fixes for {bad}");
            Check.Equal(1, Real(lexed).Count, $"{bad} is one token");
            Check.True(Real(lexed)[0].IsMalformed, $"{bad} is marked malformed");
        }
    }

    [Test]
    private static async Task Number_spellings_from_other_languages_get_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string written, string fixedText) in (ValueTuple<string, string>[])[("1e3", "1.0e3"), ("1.5E3", "1.5e3"), ("1.5e+3", "1.5e3"), ("0XFF", "0xFF"), ("0B1", "0b1"), ("2E-1", "2.0e-1")])
        {
            LexedFile lexed = Lex($"let x = {written}");
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MalformedNumber);
            Check.True(diagnostic.Fixes[0].IsMachineSafe, $"fix for {written} is machine-safe");
            string result = ApplySafeFixes(lexed);
            Check.Equal($"let x = {fixedText}", result, written);
            Check.Equal(0, Lex(result).Diagnostics.Count, $"{fixedText} lexes cleanly");
        }
    }

    [Test]
    private static async Task Misplaced_underscores_are_removed_by_the_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string written, string fixedText) in (ValueTuple<string, string>[])[("1__000", "1000"), ("1_", "1"), ("0x_FF", "0xFF"), ("1_.5", "1.5"), ("1.5_e3", "1.5e3"), ("1_000_", "1_000")])
        {
            LexedFile lexed = Lex(written);
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.MisplacedUnderscore);
            Check.True(diagnostic.Fixes[0].IsMachineSafe, $"fix for {written} is machine-safe");
            Check.Equal(fixedText, ApplySafeFixes(lexed), written);
        }
    }
}
