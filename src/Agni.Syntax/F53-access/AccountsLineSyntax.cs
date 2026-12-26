namespace Agni.Syntax;

public readonly record struct AccountsLineSyntax
{
    public AccountsLineSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.AccountsLine);

    public SyntaxNode Node { get; }

    public SyntaxToken? Manager => Node.ChildTokens().FirstOrDefault(static token => token.Kind == TokenKind.TypeName && !token.IsMissing) is { Kind: TokenKind.TypeName } manager ? manager : null;

    public SyntaxToken? SignUp => Node.ChildTokens().Skip(4).FirstOrDefault() is { Kind: TokenKind.Name, IsMissing: false } mode ? mode : null;

    public SyntaxNode? Needs => Node.ChildNode(SyntaxKind.RouteNeeds);

    public bool IsBroken => Node.ChildNode(SyntaxKind.SkippedTokens) is not null || Manager is null || SignUp is null;

    public static IEnumerable<AccountsLineSyntax> In(SyntaxNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.ChildNodes().Where(static node => node.Kind == SyntaxKind.AccountsLine).Select(static node => new AccountsLineSyntax(node));
    }
}
