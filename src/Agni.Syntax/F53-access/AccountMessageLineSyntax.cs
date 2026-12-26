namespace Agni.Syntax;

public readonly record struct AccountMessageLineSyntax
{
    public AccountMessageLineSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.AccountMessageLine);

    public SyntaxNode Node { get; }

    public static AccountMessageLineSyntax? Of(SyntaxNode function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Kind == SyntaxKind.FunctionDeclaration && function.ChildNode(SyntaxKind.AccountMessageLine) is { } line ? new AccountMessageLineSyntax(line) : null;
    }
}
