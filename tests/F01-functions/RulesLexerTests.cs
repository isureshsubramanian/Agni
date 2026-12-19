using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class RulesLexerTests
{
    [Test(Smoke = true)]
    private static async Task D116_leading_zeros_are_an_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string written, string meant) in (ValueTuple<string, string>[])[("007", "7"), ("00", "0"), ("0_07", "7"), ("0100", "100")])
        {
            LexedFile lexed = Lex(written);
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.LeadingZero);
            Check.Equal(new TextSpan(0, written.Length), diagnostic.Location.Span, $"span of {written}");
            Check.True(diagnostic.Fixes.Single().IsMachineSafe, $"removing the zeros of {written} is safe");
            Check.Equal(meant, ApplySafeFixes(lexed), $"fixed {written}");
            Check.Equal(TokenKind.IntegerLiteral, Real(lexed)[0].Kind, "still a whole number");
        }
    }

    [Test]
    private static async Task D136_decimals_with_leading_zeros_are_an_error_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach ((string written, string meant) in (ValueTuple<string, string>[])[("007.5", "7.5"), ("00.5", "0.5"), ("01.0e3", "1.0e3"), ("0_0.25", "0.25")])
        {
            LexedFile lexed = Lex(written);
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.LeadingZero);
            Check.True(diagnostic.Fixes.Single().IsMachineSafe, $"removing the zeros of {written} is safe");
            Check.Equal(meant, ApplySafeFixes(lexed), $"fixed {written}");
            Check.Equal(TokenKind.FloatLiteral, Real(lexed)[0].Kind, "still a decimal");
        }
    }

    [Test]
    private static async Task D116_zero_decimals_and_prefixed_numbers_stay_valid(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string written in (string[])["0", "0.5", "0.05", "0x07", "0b0101", "10", "100", "0.0e3"])
        {
            LexedFile lexed = Lex(written);
            Check.Equal(0, lexed.Diagnostics.Count, $"diagnostics for {written}");
        }
    }

    [Test(Smoke = true)]
    private static async Task D117_escaped_closing_brace_writes_a_brace(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("\"a\\}b \\{x\\}\"");
        Check.Equal(0, lexed.Diagnostics.Count, "no diagnostics");
        Token token = Single("\"a\\}b \\{x\\}\"", TokenKind.TextLiteral);
        Check.Equal("a}b {x}", token.TextValue, "both escaped braces");
        Check.True(!token.IsMalformed, "not malformed");
    }

    [Test]
    private static async Task D117_plain_closing_brace_stays_valid(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LexedFile lexed = Lex("\"a}b\"");
        Check.Equal(0, lexed.Diagnostics.Count, "no diagnostics");
        Check.Equal("a}b", Single("\"a}b\"", TokenKind.TextLiteral).TextValue, "plain brace kept");
    }
}
