using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private const string JsonWord = "json";
    private const string AsWord = "as";
    private const string TextWord = "text";

    private bool IsWord(string word) => Kind == TokenKind.Name && string.Equals(TextOf(Current), word, StringComparison.Ordinal);

    private void ParseJsonMark(List<SyntaxElement> children, bool isField)
    {
        bool named = IsWord(JsonWord);
        if (!named && !(isField && IsWord(AsWord)))
        {
            return;
        }

        var mark = new List<SyntaxElement>();
        if (named)
        {
            SyntaxToken word = Take();
            mark.Add(word);
            if (Kind == TokenKind.TextLiteral)
            {
                mark.Add(Take());
            }
            else
            {
                Report(DiagnosticCodes.JsonNameWrong, word.Span, $"After 'json' stands the name used in JSON, in quotes, as in 'json \"itemId\"'; found {DescribeCurrent()}.");
                if (Kind == TokenKind.TextStart)
                {
                    mark.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [ParseText()]));
                }
            }
        }

        if (isField && IsWord(AsWord))
        {
            SyntaxToken word = Take();
            mark.Add(word);
            if (IsWord(TextWord))
            {
                mark.Add(Take());
            }
            else
            {
                Report(DiagnosticCodes.JsonAsTextWrong, word.Span, $"After 'as' stands 'text', as in 'number: Int as text'; found {DescribeCurrent()}.");
            }
        }

        children.Add(new SyntaxNode(SyntaxKind.JsonMark, mark));
    }
}

public readonly record struct JsonMarkSyntax
{
    public JsonMarkSyntax(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Node = node;
    }

    public SyntaxNode Node { get; }

    public SyntaxToken? Name => Node.ChildToken(TokenKind.TextLiteral);

    public SyntaxToken? AsText
    {
        get
        {
            SyntaxToken[] words = [.. Node.ChildTokens().Where(static t => t.Kind == TokenKind.Name)];
            return words.Length >= 2 && (words.Length > 2 || Name is null) ? words[^2] : null;
        }
    }
}
