using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseKeeper(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        children.Add(Take());
        if (!TryTakeReservedWordAsName(children, "a keeper", TokenKind.OpenBrace, TokenKind.NewLine))
        {
            children.Add(ExpectName());
        }

        if (Kind is not (TokenKind.OpenBrace or TokenKind.NewLine or TokenKind.EndOfFile) && KindLaterOnLine(kind => kind == TokenKind.OpenBrace))
        {
            children.Add(SkipUntil(
                kind => kind == TokenKind.OpenBrace,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} after the keeper's name; its members in '{{ }}' come next."));
        }

        TakeLineBeforeBrace(children);
        if (Kind == TokenKind.OpenBrace)
        {
            OwnStatement(() => ParseKeeperBody(children));
        }
        else
        {
            ParseKeeperBody(children);
        }

        return new SyntaxNode(SyntaxKind.KeeperDeclaration, children);
    }

    private void ParseKeeperBody(List<SyntaxElement> children)
    {
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        children.Add(open);
        if (open.IsMissing)
        {
            return;
        }

        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                return;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            if (Kind is TokenKind.FnKeyword or TokenKind.AsyncKeyword
                || (Kind == TokenKind.MutKeyword && PeekKind(1) == TokenKind.FnKeyword)
                || (Kind == TokenKind.PubKeyword && PeekKind(1) is TokenKind.FnKeyword or TokenKind.AsyncKeyword or TokenKind.MutKeyword))
            {
                OwnStatement(() =>
                {
                    SyntaxToken? pub = TakeIf(TokenKind.PubKeyword);
                    children.Add(ParseFunction(pub));
                });
                continue;
            }

            if (Kind == TokenKind.EndOfFile || IsItemStart())
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                return;
            }

            if (Kind == TokenKind.Comma)
            {
                children.Add(OwnStatement(SkipKeeperComma));
                continue;
            }

            if (Kind == TokenKind.VarKeyword
                || ((Kind is TokenKind.Name or TokenKind.TypeName || TokenFacts.IsKeyword(Kind)) && PeekKind(1) == TokenKind.Colon))
            {
                OwnStatement(() =>
                {
                    children.Add(ParseKeeperField());
                    EndKeeperMember(children);
                });
                continue;
            }

            if (Kind == TokenKind.InvariantKeyword)
            {
                OwnStatement(() =>
                {
                    children.Add(ParseKeeperInvariant());
                    EndKeeperMember(children);
                });
                continue;
            }

            children.Add(OwnStatement(() => SkipRestOfLine(
                DiagnosticCodes.ExpectedField,
                $"Expected a keeper member such as 'var on_hand: Int', 'invariant on_hand >= 0' or a function here; found {DescribeCurrent()}.")));
        }
    }

    private SyntaxNode ParseKeeperField()
    {
        var children = new List<SyntaxElement>();
        if (Kind == TokenKind.VarKeyword)
        {
            children.Add(Take());
        }
        else
        {
            int start = Current.Span.Start;
            Report(
                DiagnosticCodes.MissingToken,
                new TextSpan(start, 0),
                "A keeper's field starts with 'var', as in 'var on_hand: Int', because its value can change inside 'with'.",
                fix: new SuggestedFix("Write 'var' in front", [new TextEdit(new SourceLocation(_file, new TextSpan(start, 0)), "var ")], false));
            children.Add(SyntaxToken.Missing(TokenKind.VarKeyword, start));
        }

        if (!TryTakeReservedWordAsName(children, "a field", TokenKind.Colon))
        {
            children.Add(ExpectName());
        }

        children.Add(Expect(TokenKind.Colon));
        children.Add(ParseType());
        return new SyntaxNode(SyntaxKind.KeeperField, children);
    }

    private SyntaxNode ParseKeeperInvariant()
    {
        SyntaxToken keyword = Take();
        SyntaxElement condition = ParseExpression();
        if (Kind == TokenKind.Equal && !NextTokenOnNewLine())
        {
            ReportEqualMeantAsComparison("A keeper's invariant is a condition");
            condition = new SyntaxNode(SyntaxKind.SkippedTokens, [condition, Take(), ParseExpression()]);
        }

        return new SyntaxNode(SyntaxKind.KeeperInvariant, [keyword, condition]);
    }

    private void EndKeeperMember(List<SyntaxElement> children)
    {
        if (Kind is TokenKind.NewLine or TokenKind.CloseBrace or TokenKind.EndOfFile
            || (Kind == TokenKind.InvariantKeyword && LineBreakBetween(_lastRealEnd, Current.Span.Start)))
        {
            return;
        }

        if (Kind == TokenKind.Comma)
        {
            children.Add(SkipKeeperComma());
            if (Kind is TokenKind.NewLine or TokenKind.CloseBrace or TokenKind.EndOfFile)
            {
                return;
            }
        }

        if (Kind == TokenKind.Equal && children.Count > 0 && children[^1] is SyntaxNode { Kind: SyntaxKind.KeeperField })
        {
            children.Add(SkipRestOfLine(
                DiagnosticCodes.ExpectedEndOfLine,
                "A keeper's field has no starting value in the declaration; the values are given when a keeper is made, as in 'Stock(on_hand: 10)'."));
            return;
        }

        children.Add(SkipRestOfLine(
            DiagnosticCodes.ExpectedEndOfLine,
            $"Each member of a keeper is on a line of its own; {DescribeCurrent()} starts something else on the same line."));
    }

    private SyntaxNode SkipKeeperComma()
    {
        SyntaxToken comma = Take();
        Report(
            DiagnosticCodes.UnexpectedToken,
            comma.Span,
            "The members of a keeper are written one per line, without commas.",
            fix: new SuggestedFix(
                "Delete the comma",
                [new TextEdit(new SourceLocation(_file, comma.Span), string.Empty)],
                isMachineSafe: Kind is TokenKind.NewLine or TokenKind.CloseBrace or TokenKind.EndOfFile));
        return new SyntaxNode(SyntaxKind.SkippedTokens, [comma]);
    }

    private SyntaxNode ParseWith(SyntaxKind kind)
    {
        var children = new List<SyntaxElement> { Take() };
        while (true)
        {
            children.Add(ParseWithTarget());
            if (Kind != TokenKind.Comma)
            {
                break;
            }

            children.Add(Take());
        }

        if (Kind is not (TokenKind.OpenBrace or TokenKind.NewLine or TokenKind.EndOfFile) && KindLaterOnLine(next => next == TokenKind.OpenBrace))
        {
            children.Add(SkipUntil(
                next => next == TokenKind.OpenBrace,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} in the 'with' line; the names it visits are separated by commas and the block in '{{ }}' comes next."));
        }

        children.Add(ParseBlock());
        return new SyntaxNode(kind, children);
    }

    private SyntaxElement ParseWithTarget()
    {
        if (Kind is TokenKind.OpenBrace or TokenKind.Comma or TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.CloseBrace)
        {
            int position = MissingPosition();
            Report(
                DiagnosticCodes.ExpectedExpression,
                new TextSpan(position, 0),
                $"'with' names the keepers it visits, as in 'with stock {{'; a name is missing here; found {DescribeCurrent()}.");
            return new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, position)]);
        }

        bool outer = _inCondition;
        _inCondition = true;
        SyntaxElement target = ParsePostfixOnly();
        _inCondition = outer;
        return target;
    }
}
