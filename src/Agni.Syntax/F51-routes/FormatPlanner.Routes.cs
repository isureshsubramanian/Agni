namespace Agni.Syntax;

internal sealed partial class FormatPlanner
{
    private void AnnotateRoute(SyntaxNode function)
    {
        if (function.Children[0] is not SyntaxNode { Kind: SyntaxKind.RouteLine or SyntaxKind.AccountMessageLine })
        {
            return;
        }

        if (function.Children.Skip(1).FirstOrDefault(static child => child is not SyntaxToken { Kind: TokenKind.NewLine }) is { } header && IsReal(header.FirstToken))
        {
            Flag(header, ItemFlags.StatementStart);
        }
    }
}
