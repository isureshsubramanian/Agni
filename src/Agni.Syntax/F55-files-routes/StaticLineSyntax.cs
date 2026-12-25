namespace Agni.Syntax;

public readonly record struct StaticLineSyntax
{
    public StaticLineSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.StaticLine);

    public SyntaxNode Node { get; }

    public SyntaxToken Word => (SyntaxToken)Node.Children[0];

    public SyntaxNode Folder => (SyntaxNode)Node.Children[1];

    public SyntaxNode? Address => Node.Children.Count > 3 && Node.Children[2] is SyntaxToken && Node.Children[3] is SyntaxNode address ? address : null;

    public SyntaxNode? Access => Node.ChildNode(SyntaxKind.RouteAccess);

    public bool IsBroken => Address is null || Access is null || Node.ChildNode(SyntaxKind.SkippedTokens) is not null;

    public static IEnumerable<StaticLineSyntax> In(SyntaxNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.ChildNodes().Where(static node => node.Kind == SyntaxKind.StaticLine).Select(static node => new StaticLineSyntax(node));
    }
}
