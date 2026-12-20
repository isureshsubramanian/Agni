using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseParallel()
    {
        SyntaxToken keyword = Take();
        if (Kind == TokenKind.ForKeyword)
        {
            return ParseParallelFor(keyword);
        }

        bool outerCondition = _inCondition;
        _inCondition = false;
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { keyword, open };
        if (!open.IsMissing)
        {
            ParseParallelItems(children, open);
        }

        _inCondition = outerCondition;
        return new SyntaxNode(SyntaxKind.ParallelExpression, children);
    }

    private void ParseParallelItems(List<SyntaxElement> children, SyntaxToken open)
    {
        bool expectItem = true;
        while (true)
        {
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                return;
            }

            if (Kind == TokenKind.EndOfFile || IsItemStart() || IsStatementKeyword(Kind) || (!expectItem && StartsNewStatementLine()))
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                return;
            }

            if (Kind == TokenKind.Comma)
            {
                if (expectItem)
                {
                    int commaIndex = _position;
                    children.Add(Skip(
                        [Take()],
                        DiagnosticCodes.ExpectedExpression,
                        "An item of this 'parallel' block is missing before this ','; write one expression between each pair of commas.",
                        commaIndex)!);
                    continue;
                }

                children.Add(Take());
                expectItem = true;
                continue;
            }

            if (IsExpressionStart(Kind))
            {
                if (!expectItem)
                {
                    children.Add(Missing(TokenKind.Comma, null));
                }

                children.Add(ParseExpression());
                expectItem = false;
                continue;
            }

            children.Add(SkipUntil(
                kind => kind is TokenKind.Comma or TokenKind.CloseBrace || IsExpressionStart(kind),
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} in this 'parallel' block; its items are expressions separated by commas, as in 'parallel {{ total(xs), count(xs) }}'."));
        }
    }

    private SyntaxNode ParseParallelFor(SyntaxToken keyword)
    {
        var children = new List<SyntaxElement> { keyword, Take(), ExpectName(), Expect(TokenKind.InKeyword) };
        children.Add(ParseCondition());
        children.Add(Kind == TokenKind.OpenBrace ? ParseBlock() : new SyntaxNode(SyntaxKind.Block, [Missing(TokenKind.OpenBrace, null)]));
        return new SyntaxNode(SyntaxKind.ParallelForExpression, children);
    }

    private SyntaxNode ParseLetPattern()
    {
        SyntaxToken open = Take();
        var parts = new List<SyntaxElement> { open };
        ParseSeparated(parts, TokenKind.CloseParen, ParseLetPatternPart, kind => kind is TokenKind.Name or TokenKind.TypeName or TokenKind.Underscore);
        parts.Add(Expect(TokenKind.CloseParen, open));
        var pattern = new SyntaxNode(SyntaxKind.LetPattern, parts);
        int count = parts.Count(part => part is SyntaxToken { IsMissing: false, Kind: TokenKind.Name or TokenKind.TypeName or TokenKind.Underscore });
        if (count < 2 && !SyntaxFacts.HasErrors(pattern))
        {
            Report(
                DiagnosticCodes.MissingToken,
                pattern.Span,
                "'let ( … )' takes two or more names or '_', one for each result, separated by commas, as in 'let (a, b) = await parallel { f(), g() }'.");
        }

        return pattern;
    }

    private SyntaxElement ParseLetPatternPart()
    {
        SyntaxToken name = ExpectNameOrUnderscore();
        if (Kind != TokenKind.Colon || name.IsMissing)
        {
            return name;
        }

        int index = _position;
        SyntaxNode type = Skip(
            [Take(), ParseType()],
            DiagnosticCodes.UnexpectedToken,
            "'let ( … )' takes names without types; each name gets the type of its result. Remove the ': Type'.",
            index)!;
        return new SyntaxNode(SyntaxKind.SkippedTokens, [name, type]);
    }

    private void FinishLetPattern(List<SyntaxElement> children)
    {
        if (Kind == TokenKind.Colon)
        {
            int index = _position;
            children.Add(Skip(
                [Take(), ParseType()],
                DiagnosticCodes.UnexpectedToken,
                "'let ( … )' takes no type; each name gets the type of its result. Remove the ': Type'.",
                index)!);
        }

        children.Add(Expect(TokenKind.Equal));
        children.Add(ParseExpression());
    }
}
