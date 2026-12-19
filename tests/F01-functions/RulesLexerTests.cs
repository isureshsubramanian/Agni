using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class RulesLexerTests
{
    [Test]
    private static Task Lexer_language_rules_and_fixes(CancellationToken cancellationToken)
    {
        (string Label, (string Written, string Meant)[] Numbers, TokenKind Kind, bool CheckSpan)[] leadingZeros =
        [
            ("D136 decimals with leading zeros are an error with a safe fix",
                [("007.5", "7.5"), ("00.5", "0.5"), ("01.0e3", "1.0e3"), ("0_0.25", "0.25")],
                TokenKind.FloatLiteral, false),
        ];
        FunctionRows.Run(
            leadingZeros,
            static row => row.Label,
            static row => VerifyLeadingZeros(row.Numbers, row.Kind, row.CheckSpan),
            cancellationToken);

        string[] validNumbers = ["0", "0.5", "0.05", "0x07", "0b0101", "10", "100", "0.0e3"];
        FunctionRows.Run(
            validNumbers,
            static written => written,
            static written => Check.Equal(0, Lex(written).Diagnostics.Count, $"diagnostics for {written}"),
            cancellationToken);

        VerifyBraceText("\"a}b\"", "a}b", "plain brace kept", checkMalformed: false);
        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, (string Written, string Meant)[] Numbers, TokenKind Kind, bool CheckSpan)[] leadingZeros =
        [
            ("D116 leading zeros are an error with a safe fix",
                [("007", "7"), ("00", "0"), ("0_07", "7"), ("0100", "100")],
                TokenKind.IntegerLiteral, true),
        ];
        FunctionRows.Run(
            leadingZeros,
            static row => row.Label,
            static row => VerifyLeadingZeros(row.Numbers, row.Kind, row.CheckSpan),
            cancellationToken);

        VerifyBraceText("\"a\\}b \\{x\\}\"", "a}b {x}", "both escaped braces", checkMalformed: true);
        return Task.CompletedTask;
    }

    private static void VerifyLeadingZeros(
        (string Written, string Meant)[] numbers, TokenKind kind, bool checkSpan)
    {
        foreach ((string written, string meant) in numbers)
        {
            LexedFile lexed = Lex(written);
            Diagnostic diagnostic = OnlyDiagnostic(lexed, DiagnosticCodes.LeadingZero);
            if (checkSpan)
            {
                Check.Equal(new TextSpan(0, written.Length), diagnostic.Location.Span, $"span of {written}");
            }

            Check.True(diagnostic.Fixes.Single().IsMachineSafe, $"removing the zeros of {written} is safe");
            Check.Equal(meant, ApplySafeFixes(lexed), $"fixed {written}");
            Check.Equal(kind, Real(lexed)[0].Kind, $"token kind of {written}");
        }
    }

    private static void VerifyBraceText(string source, string expected, string label, bool checkMalformed)
    {
        LexedFile lexed = Lex(source);
        Check.Equal(0, lexed.Diagnostics.Count, $"{label}: no diagnostics");
        Token token = Single(source, TokenKind.TextLiteral);
        Check.Equal(expected, token.TextValue, label);
        if (checkMalformed)
        {
            Check.True(!token.IsMalformed, $"{label}: not malformed");
        }
    }
}
