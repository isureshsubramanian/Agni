namespace Agni.Syntax;

public sealed partial class Parser
{
    private void ParsePersonalMark(List<SyntaxElement> children)
    {
        while (IsWord(PersonalWords.Personal) && PeekKind(1) is not TokenKind.Colon)
        {
            children.Add(new SyntaxNode(SyntaxKind.PersonalMark, [Take()]));
        }
    }
}
