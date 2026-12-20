using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void RefuseKeeperSyntaxUntilChecked()
    {
        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            switch (node.Kind)
            {
                case SyntaxKind.KeeperDeclaration:
                    SyntaxToken? keyword = node.ChildToken(TokenKind.KeeperKeyword);
                    if (keyword is not null)
                    {
                        ReportNotYetSupported(keyword.Span, "Keepers are");
                    }

                    if (new KeeperSyntax(node).Name is { Kind: TokenKind.TypeName } name)
                    {
                        _unsupportedTypeNames.Add(TextOf(name));
                    }

                    break;
                case SyntaxKind.WithStatement:
                case SyntaxKind.WithExpression:
                    ReportNotYetSupported(node.FirstToken.Span, "'with' blocks are");
                    break;
                default:
                    break;
            }
        }
    }
}
