namespace Agni.Syntax;

internal sealed partial class FormatPlanner
{
    private void AnnotateParallel(SyntaxNode node)
    {
        List<SyntaxElement> parts = [.. node.Children.Skip(1).Where(static child => child is not SyntaxToken { Kind: TokenKind.NewLine })];
        if (parts.Count < 2
            || parts[0] is not SyntaxToken { Kind: TokenKind.OpenBrace } open || !IsReal(open)
            || parts[^1] is not SyntaxToken { Kind: TokenKind.CloseBrace } close || !IsReal(close))
        {
            return;
        }

        bool empty = parts.Count == 2;
        bool multi = empty ? HasCommentBetweenChildren(parts) : HasBreakBetweenChildren(parts);
        Role(open, multi ? ItemRole.MultiOpen : ItemRole.PlainOpen);
        Role(close, multi ? ItemRole.MultiClose : ItemRole.PlainClose);
        if (!multi && parts.Count >= 4 && parts[^2] is SyntaxToken { Kind: TokenKind.Comma } comma && IsReal(comma))
        {
            Flag(comma, ItemFlags.DropComma);
        }
    }

    private void AnnotateParallelFor(SyntaxNode node)
    {
        if (node.ChildNode(SyntaxKind.Block) is { } body)
        {
            DecideInline(body, allowInline: true);
        }
    }
}
