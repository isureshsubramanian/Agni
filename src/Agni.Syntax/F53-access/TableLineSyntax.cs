namespace Agni.Syntax;

public readonly record struct TableLineSyntax
{
    public TableLineSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TableLine);

    public SyntaxNode Node { get; }

    public SyntaxToken Word => (SyntaxToken)Node.Children[0];

    public bool IsShared => Word.Kind != TokenKind.OwnedKeyword;

    public SyntaxToken? Target => Node.Children.Count > 1 && Node.Children[1] is SyntaxToken { Kind: TokenKind.TextLiteral, IsMissing: false } text ? text : null;

    public SyntaxNode? Through => Node.ChildNode(SyntaxKind.TableThrough);

    public SyntaxToken? Parent => Through?.ChildToken(TokenKind.TextLiteral) is { IsMissing: false } parent ? parent : null;

    public IEnumerable<SyntaxNode> Also => Node.ChildNodes().Where(static child => child.Kind == SyntaxKind.TableAlso);

    public bool IsBroken => Target is null || Node.ChildNode(SyntaxKind.SkippedTokens) is not null || (Through is not null && Parent is null);

    public static IEnumerable<TableLineSyntax> In(SyntaxNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.ChildNodes().Where(static node => node.Kind == SyntaxKind.TableLine).Select(static node => new TableLineSyntax(node));
    }

    public static IEnumerable<SyntaxToken> Roles(SyntaxNode also)
    {
        ArgumentNullException.ThrowIfNull(also);
        return also.ChildTokens().Where(static token => token.Kind == TokenKind.TypeName && !token.IsMissing);
    }
}
