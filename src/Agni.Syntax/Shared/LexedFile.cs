using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed class LexedFile
{
    public LexedFile(SourceFile file, IReadOnlyList<Token> tokens, IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(diagnostics);
        File = file;
        Tokens = [.. tokens];
        Diagnostics = [.. diagnostics];
    }

    public SourceFile File { get; }

    public IReadOnlyList<Token> Tokens { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public string TextOf(Token token) => File.Text.Substring(token.Span.Start, token.Span.Length);

    public ReadOnlySpan<char> SpanOf(Token token) => File.Text.AsSpan(token.Span.Start, token.Span.Length);

    public string FullTextOf(Token token) => File.Text.Substring(token.FullSpan.Start, token.FullSpan.Length);

    public IReadOnlyList<TriviaPiece> LeadingTrivia(Token token) => Trivia.Split(File.Text, token.LeadingTriviaSpan);

    public IReadOnlyList<TriviaPiece> TrailingTrivia(Token token) => Trivia.Split(File.Text, token.TrailingTriviaSpan);

    public string Rebuild()
    {
        var text = new StringBuilder(File.Text.Length);
        foreach (Token token in Tokens)
        {
            if (!token.IsSynthetic)
            {
                text.Append(File.Text, token.FullSpan.Start, token.FullSpan.Length);
            }
        }

        return text.ToString();
    }
}
