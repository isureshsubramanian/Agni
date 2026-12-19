namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseFunctionExpression()
    {
        var children = new List<SyntaxElement> { Take(), ParseParameters() };
        if (ParseReturnType() is { } returnType)
        {
            children.Add(returnType);
        }

        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.FunctionExpression, children);
    }

    private SyntaxNode ParseFunctionTypeParameter()
    {
        if (Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword)
        {
            SyntaxToken marker = Take();
            return new SyntaxNode(SyntaxKind.TypeReference, [marker, ParseType()]);
        }

        return ParseType();
    }

    private SyntaxNode ParseFunctionType()
    {
        SyntaxToken keyword = Take();
        if (!EnterNesting())
        {
            SyntaxNode deep = SkipTooDeep();
            LeaveNesting();
            return new SyntaxNode(SyntaxKind.TypeReference, [keyword, deep]);
        }

        SyntaxToken open = Take();
        var parameters = new List<SyntaxElement> { open };
        ParseSeparated(parameters, TokenKind.CloseParen, ParseFunctionTypeParameter, kind => kind is TokenKind.TypeName or TokenKind.Name or TokenKind.FnKeyword or TokenKind.MutKeyword or TokenKind.OwnedKeyword);
        parameters.Add(Expect(TokenKind.CloseParen, open));
        var children = new List<SyntaxElement> { keyword, new SyntaxNode(SyntaxKind.FunctionTypeParameters, parameters) };
        if (Kind == TokenKind.Arrow)
        {
            children.Add(new SyntaxNode(SyntaxKind.ReturnType, [Take(), ParseType()]));
        }

        LeaveNesting();
        return new SyntaxNode(SyntaxKind.TypeReference, children);
    }
}
