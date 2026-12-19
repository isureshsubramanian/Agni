using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerErrorTests
{
    [Test]
    private static Task Lexing_and_reporting_invalid_input(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<LexedFile> Verify)[] lexedSources =
        [
            (
                "Unknown characters become one token each and lexing goes on",
                "let a = 1 @ 2\nlet caf\u00e9 = \U0001F525\n",
                static lexed =>
                {
                    Check.Equal(3, lexed.Diagnostics.Count, "diagnostics");
                    Check.True(lexed.Diagnostics.All(d => d.Code == DiagnosticCodes.UnknownCharacter.Code), "all unknown characters");
                    List<Token> unknown = [.. Real(lexed).Where(t => t.Kind == TokenKind.Unknown)];
                    Check.SameItems(["@", "\u00e9", "\U0001F525"], unknown.Select(lexed.TextOf), "one token per character");
                    Check.True(unknown.All(t => t.IsMalformed), "unknown tokens are malformed");
                    Check.Contains("U+1F525", lexed.Diagnostics[2].Message);
                    Check.True(!lexed.Diagnostics[0].Fixes[0].IsMachineSafe, "deleting is only a suggestion");
                    Check.Equal(2, lexed.Tokens.Count(t => t.Kind == TokenKind.NewLine), "both lines still end");
                    RoundTrips(lexed);
                }),
            (
                "A semicolon at a line end is removed by a safe fix",
                "let a = 1;\nlet b = 2; // two\n",
                static lexed =>
                {
                    Check.Equal(2, lexed.Diagnostics.Count, "diagnostics");
                    Check.True(lexed.Diagnostics.All(d => d.Code == DiagnosticCodes.SemicolonNotUsed.Code && d.Fixes[0].IsMachineSafe), "safe fixes");
                    Check.Equal("let a = 1\nlet b = 2 // two\n", ApplySafeFixes(lexed), "fixed text");

                    LexedFile between = Lex("let a = 1; let b = 2");
                    Diagnostic diagnostic = OnlyDiagnostic(between, DiagnosticCodes.SemicolonNotUsed);
                    Check.True(!diagnostic.Fixes[0].IsMachineSafe, "between two statements the fix needs a person");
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
                "Every lexer code is registered in order with words for people",
                static () =>
                {
                    DiagnosticCodeInfo[] codes =
                    [
                        DiagnosticCodes.UnknownCharacter,
                        DiagnosticCodes.SemicolonNotUsed,
                        DiagnosticCodes.TextNotClosed,
                        DiagnosticCodes.UnknownEscape,
                        DiagnosticCodes.BadCharacterEscape,
                        DiagnosticCodes.TextInsertNotClosed,
                        DiagnosticCodes.WholeNumberTooBig,
                        DiagnosticCodes.DecimalNumberTooBig,
                        DiagnosticCodes.MalformedNumber,
                        DiagnosticCodes.MisplacedUnderscore,
                    ];
                    for (int i = 0; i < codes.Length; i++)
                    {
                        Check.Equal($"AGNI{1001 + i}", codes[i].Code, codes[i].Title);
                        Check.True(ReferenceEquals(DiagnosticCodes.Find(codes[i].Code), codes[i]), $"{codes[i].Code} is in the registry");
                        Check.True(codes[i].Explanation.Length > 60, $"{codes[i].Code} explains itself");
                    }

                    Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "registry is well formed");
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static async Task The_lexer_never_throws_and_always_rebuilds_the_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var all = new StringBuilder();
        for (int c = 0; c < 0x300; c++)
        {
            all.Append((char)c);
        }

        string[] samples =
        [
            all.ToString(),
            "\"",
            "\"{",
            "\"{\"{\"{",
            "}}}{{{",
            "\"a\\",
            "\"\\u{",
            "0x",
            "1.",
            "1e",
            "\uD800 lone high and low \uDC00",
            "\uFEFFfn main() {}",
            ")]}",
            "\"{)]}\" ) ] }",
            new string('/', 2) + " only",
            string.Empty,
            "\r",
            "\r\n\r\n",
            "a\u00A0b",
        ];

        foreach (string sample in samples)
        {
            LexedFile lexed = Lex(sample);
            RoundTrips(lexed);
            foreach (Diagnostic diagnostic in lexed.Diagnostics)
            {
                Check.True(DiagnosticCodes.Find(diagnostic.Code) is not null, $"{diagnostic.Code} is registered");
            }
        }
    }

    [Test(FullGate = true)]
    private static async Task Deep_nesting_does_not_overflow_the_stack(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string open = new('(', 200_000);
        string text = "let a = " + open + "1" + new string(')', 200_000) + "\nlet b = \"" + string.Concat(Enumerable.Repeat("{\"", 20_000)) + "\n";
        LexedFile lexed = Lex(text);
        RoundTrips(lexed);
        Check.Equal(TokenKind.EndOfFile, lexed.Tokens[^1].Kind, "reached the end");
    }
}
