using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class LexerSupport
{
    public static LexedFile Lex(string text) => Lexer.Lex(new SourceFile("test.agni", text));

    public static List<Token> Real(LexedFile lexed) =>
        [.. lexed.Tokens.Where(t => t.Kind is not TokenKind.NewLine and not TokenKind.EndOfFile)];

    public static string Kinds(string text, bool withNewLines = false)
    {
        LexedFile lexed = Lex(text);
        return string.Join(" ", lexed.Tokens
            .Where(t => t.Kind != TokenKind.EndOfFile && (withNewLines || t.Kind != TokenKind.NewLine))
            .Select(t => t.Kind.ToString()));
    }

    public static Token Single(string text, TokenKind kind)
    {
        List<Token> tokens = Real(Lex(text));
        Check.Equal(1, tokens.Count, $"token count of {text}");
        Check.Equal(kind, tokens[0].Kind, $"kind of {text}");
        return tokens[0];
    }

    public static Diagnostic OnlyDiagnostic(LexedFile lexed, DiagnosticCodeInfo code)
    {
        Check.Equal(1, lexed.Diagnostics.Count, "diagnostic count for " + lexed.File.Text);
        Diagnostic diagnostic = lexed.Diagnostics[0];
        Check.Equal(code.Code, diagnostic.Code, "code for " + lexed.File.Text);
        Check.Equal(Severity.Error, diagnostic.Severity, "severity");
        Check.True(DiagnosticCodes.Find(diagnostic.Code) is not null, $"{diagnostic.Code} is registered");
        return diagnostic;
    }

    public static string ApplySafeFixes(LexedFile lexed)
    {
        FixResult result = FixApplier.Apply(lexed.File, lexed.Diagnostics);
        Check.True(result.Succeeded, string.Join("; ", result.Problems));
        return result.Text;
    }

    public static void RoundTrips(LexedFile lexed)
    {
        Check.Equal(lexed.File.Text, lexed.Rebuild(), "rebuilt text");
        int expected = 0;
        foreach (Token token in lexed.Tokens)
        {
            if (token.IsSynthetic)
            {
                Check.True(token.Span.IsEmpty && token.FullSpan.IsEmpty, "a NewLine token has no text");
                continue;
            }

            Check.Equal(expected, token.FullSpan.Start, $"full span of {token} starts where the previous ended");
            expected = token.FullSpan.End;
            if (!token.LeadingTriviaSpan.IsEmpty)
            {
                lexed.LeadingTrivia(token);
            }

            if (!token.TrailingTriviaSpan.IsEmpty)
            {
                lexed.TrailingTrivia(token);
            }
        }

        Check.Equal(lexed.File.Text.Length, expected, "tokens cover the whole text");
        Check.Equal(TokenKind.EndOfFile, lexed.Tokens[^1].Kind, "last token");
    }
}
