using Agni.Syntax;

namespace Agni.Semantics;

public static class Checker
{
    public static CheckedFile Check(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return new FileChecker(tree).Run();
    }
}
