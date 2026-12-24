using Agni.Diagnostics;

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

        if (Kind == TokenKind.FatArrow)
        {
            SyntaxToken arrow = Take();
            Report(
                DiagnosticCodes.UnexpectedToken,
                arrow.Span,
                "An inline function's body is written in '{ }', not after '=>', as in 'fn(x: Int) -> Int { x + 1 }'.");
            var skipped = new List<SyntaxElement> { arrow };
            if (!AtEndOfStatement && Kind is not (TokenKind.Comma or TokenKind.CloseParen or TokenKind.CloseBracket))
            {
                skipped.Add(ParseExpression());
            }

            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
            int missingAt = MissingPosition();
            children.Add(new SyntaxNode(
                SyntaxKind.Block,
                [
                    SyntaxToken.Missing(TokenKind.OpenBrace, missingAt),
                    SyntaxToken.Missing(TokenKind.CloseBrace, missingAt),
                ]));
            return new SyntaxNode(SyntaxKind.FunctionExpression, children);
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
