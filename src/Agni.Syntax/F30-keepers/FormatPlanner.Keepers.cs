namespace Agni.Syntax;

internal sealed partial class FormatPlanner
{
    private void AnnotateKeeperSyntax(SyntaxNode node)
    {
        switch (node.Kind)
        {
            case SyntaxKind.KeeperDeclaration:
                AnnotateKeeperMembers(node);
                break;
            case SyntaxKind.WithExpression:
            case SyntaxKind.WithStatement:
                if (node.ChildNode(SyntaxKind.Block) is { } body)
                {
                    DecideInline(body, allowInline: true);
                }

                break;
            default:
                break;
        }
    }

    private void AnnotateKeeperMembers(SyntaxNode keeper)
    {
        int openIndex = -1;
        for (int i = 0; i < keeper.Children.Count; i++)
        {
            if (keeper.Children[i] is SyntaxToken { Kind: TokenKind.OpenBrace })
            {
                openIndex = i;
                break;
            }
        }

        if (openIndex < 0 || keeper.Children[openIndex] is not SyntaxToken open || !IsReal(open))
        {
            return;
        }

        Role(open, ItemRole.ExplodedOpen);
        if (keeper.Children[^1] is SyntaxToken { Kind: TokenKind.CloseBrace } close && IsReal(close))
        {
            Role(close, ItemRole.ExplodedClose);
        }

        for (int i = openIndex + 1; i < keeper.Children.Count; i++)
        {
            if (keeper.Children[i] is SyntaxNode member)
            {
                Flag(member, ItemFlags.StatementStart);
            }
        }
    }
}
