using Agni.Diagnostics;

namespace Agni.Syntax;

public abstract class SyntaxElement
{
    private protected SyntaxElement()
    {
    }

    public abstract TextSpan Span { get; }

    public abstract TextSpan FullSpan { get; }

    public abstract SyntaxToken FirstToken { get; }

    public abstract SyntaxToken LastToken { get; }
}

public sealed class SyntaxToken : SyntaxElement
{
    public SyntaxToken(Token token, bool isMissing = false)
    {
        if (isMissing && token.FullSpan.Length != 0)
        {
            throw new ArgumentException("A missing token takes up no text.", nameof(token));
        }

        Token = token;
        IsMissing = isMissing;
    }

    public Token Token { get; }

    public TokenKind Kind => Token.Kind;

    public bool IsMissing { get; }

    public bool IsSynthetic => Token.IsSynthetic;

    public override TextSpan Span => Token.Span;

    public override TextSpan FullSpan => Token.FullSpan;

    public override SyntaxToken FirstToken => this;

    public override SyntaxToken LastToken => this;

    public static SyntaxToken Missing(TokenKind kind, int position) =>
        new(new Token(kind, new TextSpan(position, 0), new TextSpan(position, 0)), isMissing: true);

    public override string ToString() => IsMissing ? $"missing {Kind}" : Token.ToString();
}

public sealed class SyntaxNode : SyntaxElement
{
    private readonly SyntaxElement[] _children;

    public SyntaxNode(SyntaxKind kind, IEnumerable<SyntaxElement> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        _children = [.. children];
        if (_children.Length == 0)
        {
            throw new ArgumentException("A node holds at least one token.", nameof(children));
        }

        foreach (SyntaxElement child in _children)
        {
            ArgumentNullException.ThrowIfNull(child, nameof(children));
        }

        Kind = kind;
        FirstToken = _children[0].FirstToken;
        LastToken = _children[^1].LastToken;
    }

    public SyntaxKind Kind { get; }

    public IReadOnlyList<SyntaxElement> Children => _children;

    public override SyntaxToken FirstToken { get; }

    public override SyntaxToken LastToken { get; }

    public override TextSpan Span => TextSpan.FromBounds(FirstToken.Span.Start, Math.Max(FirstToken.Span.Start, LastToken.Span.End));

    public override TextSpan FullSpan => TextSpan.FromBounds(FirstToken.FullSpan.Start, Math.Max(FirstToken.FullSpan.Start, LastToken.FullSpan.End));

    public IEnumerable<SyntaxNode> ChildNodes() => _children.OfType<SyntaxNode>();

    public IEnumerable<SyntaxToken> ChildTokens() => _children.OfType<SyntaxToken>();

    public SyntaxNode? ChildNode(SyntaxKind kind) => ChildNodes().FirstOrDefault(n => n.Kind == kind);

    public SyntaxToken? ChildToken(TokenKind kind) => ChildTokens().FirstOrDefault(t => t.Kind == kind);

    public IEnumerable<SyntaxToken> DescendantTokens()
    {
        var pending = new Stack<SyntaxElement>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            SyntaxElement element = pending.Pop();
            if (element is SyntaxToken token)
            {
                yield return token;
                continue;
            }

            SyntaxElement[] children = ((SyntaxNode)element)._children;
            for (int i = children.Length - 1; i >= 0; i--)
            {
                pending.Push(children[i]);
            }
        }
    }

    public IEnumerable<SyntaxNode> DescendantNodesAndSelf()
    {
        var pending = new Stack<SyntaxNode>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            SyntaxNode node = pending.Pop();
            yield return node;
            for (int i = node._children.Length - 1; i >= 0; i--)
            {
                if (node._children[i] is SyntaxNode child)
                {
                    pending.Push(child);
                }
            }
        }
    }

    public override string ToString() => $"{Kind} {Span}";
}
