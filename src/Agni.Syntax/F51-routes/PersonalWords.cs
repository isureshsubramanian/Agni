namespace Agni.Syntax;

public static class PersonalWords
{
    public const string Personal = "personal";

    public static bool IsPersonal(SyntaxNode field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Kind == SyntaxKind.Field && field.ChildNode(SyntaxKind.PersonalMark) is not null;
    }

    public static IEnumerable<SyntaxNode> Marks(SyntaxNode field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.ChildNodes().Where(static node => node.Kind == SyntaxKind.PersonalMark);
    }
}
