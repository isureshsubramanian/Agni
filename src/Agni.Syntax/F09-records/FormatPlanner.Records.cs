namespace Agni.Syntax;

internal sealed partial class FormatPlanner
{
    private void AnnotateData(SyntaxNode node)
    {
        switch (node.Kind)
        {
            case SyntaxKind.RecordDeclaration:
                foreach (SyntaxNode child in node.ChildNodes().Where(n => n.Kind == SyntaxKind.NotYetSupported))
                {
                    Flag(child, ItemFlags.NoSpaceBefore);
                }

                break;
            case SyntaxKind.RecordBody:
            case SyntaxKind.MatchBody:
                AnnotateMembers(node, exploded: true);
                break;
            case SyntaxKind.ChoiceBody:
                AnnotateMembers(node, exploded: HasMemberBreak(node));
                break;
            case SyntaxKind.FieldList:
            case SyntaxKind.PatternList:
                AnnotateGroup(node);
                if (node.Children[0] is SyntaxToken open && IsReal(open))
                {
                    Flag(open, ItemFlags.NoSpaceBefore);
                }

                break;
            case SyntaxKind.Pattern:
                if (node.Children.Count > 1 && node.Children[0] is SyntaxToken { Kind: TokenKind.Minus } minus && IsReal(minus))
                {
                    Flag(minus, ItemFlags.NoSpaceAfter);
                }

                break;
            default:
                break;
        }
    }

    private void AnnotateMembers(SyntaxNode body, bool exploded)
    {
        if (body.Children[0] is not SyntaxToken { Kind: TokenKind.OpenBrace } open || !IsReal(open))
        {
            return;
        }

        bool hasMembers = body.ChildNodes().Any();
        bool inline = !exploded && hasMembers;
        Role(open, inline ? ItemRole.InlineOpen : ItemRole.ExplodedOpen);
        if (body.Children[^1] is SyntaxToken { Kind: TokenKind.CloseBrace } close && IsReal(close))
        {
            Role(close, inline ? ItemRole.InlineClose : ItemRole.ExplodedClose);
        }

        if (!inline)
        {
            foreach (SyntaxNode member in body.ChildNodes())
            {
                Flag(member, ItemFlags.StatementStart);
            }
        }

        SyntaxToken[] commas = [.. body.ChildTokens().Where(t => t.Kind == TokenKind.Comma && IsReal(t))];
        if (!inline)
        {
            foreach (SyntaxToken comma in commas)
            {
                Flag(comma, ItemFlags.DropComma);
            }
        }
        else if (body.Children.Count >= 2 && body.Children[^2] is SyntaxToken { Kind: TokenKind.Comma } trailing && IsReal(trailing))
        {
            Flag(trailing, ItemFlags.DropComma);
        }
    }

    private bool HasMemberBreak(SyntaxNode body)
    {
        SyntaxToken? previous = null;
        foreach (SyntaxElement child in body.Children)
        {
            if (child is SyntaxToken { IsSynthetic: true } or SyntaxToken { IsMissing: true })
            {
                continue;
            }

            SyntaxToken first = child.FirstToken;
            if (previous is not null && IsReal(first) && HasLineBreak(previous.Span.End, first.Span.Start))
            {
                return true;
            }

            if (IsReal(child.LastToken))
            {
                previous = child.LastToken;
            }
        }

        return false;
    }
}
