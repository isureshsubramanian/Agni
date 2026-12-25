using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseDataTypeArguments()
    {
        if (!EnterNesting())
        {
            SyntaxNode deep = SkipTooDeep();
            LeaveNesting();
            return deep;
        }

        SyntaxToken open = Take();
        var arguments = new List<SyntaxElement> { open };
        ParseSeparated(arguments, TokenKind.Greater, ParseType, kind => kind is TokenKind.TypeName or TokenKind.Name or TokenKind.FnKeyword);
        arguments.Add(Expect(TokenKind.Greater, open));
        LeaveNesting();
        return new SyntaxNode(SyntaxKind.TypeArgumentList, arguments);
    }

    private bool LooksLikeDataTypeApplication(SyntaxToken name)
    {
        if (Current.Span.Start != name.Span.End)
        {
            return false;
        }

        int depth = 1;
        for (int offset = 1; ; offset++)
        {
            switch (PeekKind(offset))
            {
                case TokenKind.Less:
                    depth++;
                    break;
                case TokenKind.Greater or TokenKind.GreaterGreater:
                    depth -= PeekKind(offset) == TokenKind.GreaterGreater ? 2 : 1;
                    if (depth <= 0)
                    {
                        TokenKind next = PeekKind(offset + 1);
                        return depth == 0 && (next == TokenKind.OpenParen || !IsExpressionStart(next));
                    }

                    break;
                case TokenKind.EndOfFile or TokenKind.NewLine or TokenKind.OpenBrace or TokenKind.CloseBrace or TokenKind.Equal:
                    return false;
            }
        }
    }

    private SyntaxNode ParseRecord(SyntaxToken? pub)
    {
        List<SyntaxElement> children = StartTypeDeclaration(pub);
        if (Kind == TokenKind.Colon)
        {
            children.Add(ParseProvidedInterfaces());
        }

        TakeLineBeforeBrace(children);
        children.Add(Kind == TokenKind.OpenBrace ? OwnStatement(ParseRecordBody) : ParseRecordBody());
        return new SyntaxNode(SyntaxKind.RecordDeclaration, children);
    }

    private SyntaxNode ParseChoice(SyntaxToken? pub)
    {
        List<SyntaxElement> children = StartTypeDeclaration(pub);
        TakeLineBeforeBrace(children);
        children.Add(Kind == TokenKind.OpenBrace ? OwnStatement(ParseChoiceBody) : ParseChoiceBody());
        return new SyntaxNode(SyntaxKind.ChoiceDeclaration, children);
    }

    private List<SyntaxElement> StartTypeDeclaration(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        SyntaxToken keyword = Take();
        children.Add(keyword);
        string what = keyword.Kind == TokenKind.RecordKeyword ? "a record" : "a choice";
        if (!TryTakeReservedWordAsName(children, what, TokenKind.OpenBrace, TokenKind.NewLine, TokenKind.Less, TokenKind.Colon))
        {
            children.Add(ExpectName());
        }

        if (Kind == TokenKind.Less)
        {
            children.Add(ParseGenericParameters());
        }

        return children;
    }

    private void TakeLineBeforeBrace(List<SyntaxElement> children)
    {
        if (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace)
        {
            children.Add(Take());
        }
    }

    private SyntaxNode ParseRecordBody()
    {
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { open };
        if (open.IsMissing)
        {
            return new SyntaxNode(SyntaxKind.RecordBody, children);
        }

        bool commaAllowed = false;
        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                commaAllowed = false;
                continue;
            }

            if (Kind == TokenKind.Comma)
            {
                children.Add(commaAllowed ? Take() : OwnStatement(SkipStrayComma));
                commaAllowed = false;
                continue;
            }

            commaAllowed = true;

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
                break;
            }

            if ((Kind is TokenKind.Name or TokenKind.TypeName || TokenFacts.IsKeyword(Kind)) && PeekKind(1) == TokenKind.Colon)
            {
                OwnStatement(() =>
                {
                    children.Add(ParseField());
                    EndListMember(children);
                });
                continue;
            }

            children.Add(OwnStatement(() => SkipRestOfLine(
                DiagnosticCodes.ExpectedField,
                $"Expected a field such as 'name: Text' or a function here; found {DescribeCurrent()}.")));
        }

        return new SyntaxNode(SyntaxKind.RecordBody, children);
    }

    private void EndListMember(List<SyntaxElement> children)
    {
        if (Kind is TokenKind.NewLine or TokenKind.Comma or TokenKind.CloseBrace or TokenKind.EndOfFile)
        {
            return;
        }

        Report(
            DiagnosticCodes.ExpectedEndOfLine,
            Current.Span,
            $"Each field and each case ends at the end of its line or at a comma; {DescribeCurrent()} starts another on the same line.");
        if (!(Kind is TokenKind.Name or TokenKind.TypeName))
        {
            children.Add(SkipRestOfLine(DiagnosticCodes.UnexpectedToken, $"Unexpected {DescribeCurrent()}."));
        }
    }

    private SyntaxNode ParseField()
    {
        var children = new List<SyntaxElement>();
        if (!TryTakeReservedWordAsName(children, "a field", TokenKind.Colon))
        {
            children.Add(ExpectName());
        }

        children.Add(Expect(TokenKind.Colon));
        children.Add(ParseType());
        ParsePersonalMark(children);
        ParseJsonMark(children, isField: true);
        ParsePersonalMark(children);
        return new SyntaxNode(SyntaxKind.Field, children);
    }

    private SyntaxNode SkipStrayComma()
    {
        SyntaxToken comma = Take();
        Report(
            DiagnosticCodes.UnexpectedToken,
            comma.Span,
            "A comma may only follow a field or a case, once; this comma has no field or case before it.",
            fix: new SuggestedFix("Delete the comma", [new TextEdit(new SourceLocation(_file, comma.Span), string.Empty)], isMachineSafe: true));
        return new SyntaxNode(SyntaxKind.SkippedTokens, [comma]);
    }

    private SyntaxNode ParseChoiceBody()
    {
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { open };
        if (open.IsMissing)
        {
            return new SyntaxNode(SyntaxKind.ChoiceBody, children);
        }

        bool commaAllowed = false;
        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                commaAllowed = false;
                continue;
            }

            if (Kind == TokenKind.Comma)
            {
                children.Add(commaAllowed ? Take() : OwnStatement(SkipStrayComma));
                commaAllowed = false;
                continue;
            }

            commaAllowed = true;

            if (Kind == TokenKind.EndOfFile || IsItemStart())
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                break;
            }

            if (IsCaseMarkOnItsOwnLine())
            {
                children.Add(OwnStatement(SkipCaseMarkOnItsOwnLine));
                continue;
            }

            if (Kind is TokenKind.TypeName or TokenKind.Name
                || (TokenFacts.IsKeyword(Kind) && PeekKind(1) is TokenKind.OpenParen or TokenKind.Comma or TokenKind.NewLine or TokenKind.CloseBrace))
            {
                OwnStatement(() =>
                {
                    children.Add(ParseCase());
                    EndListMember(children);
                });
                continue;
            }

            children.Add(OwnStatement(() => SkipRestOfLine(
                DiagnosticCodes.ExpectedCase,
                $"Expected a case such as 'Circle(radius: Float)' here; found {DescribeCurrent()}.")));
        }

        return new SyntaxNode(SyntaxKind.ChoiceBody, children);
    }

    private SyntaxNode ParseCase()
    {
        var children = new List<SyntaxElement>();
        if (!TryTakeReservedWordAsName(children, "a case", TokenKind.OpenParen, TokenKind.Comma, TokenKind.NewLine, TokenKind.CloseBrace))
        {
            children.Add(Take());
        }

        if (Kind == TokenKind.OpenParen)
        {
            SyntaxToken open = Take();
            var fields = new List<SyntaxElement> { open };
            if (Kind == TokenKind.CloseParen)
            {
                Report(DiagnosticCodes.ExpectedCase, Current.Span, "A case with parentheses needs at least one field.");
            }
            ParseSeparated(fields, TokenKind.CloseParen, ParseField, kind => kind is TokenKind.Name or TokenKind.TypeName || TokenFacts.IsKeyword(kind));
            fields.Add(Expect(TokenKind.CloseParen, open));
            children.Add(new SyntaxNode(SyntaxKind.FieldList, fields));
        }

        bool jsonFirst = IsWord(JsonWord);
        if (jsonFirst)
        {
            ParseJsonMark(children, isField: false);
        }

        ParseFailureChoiceMarks(children);
        if (!jsonFirst)
        {
            ParseJsonMark(children, isField: false);
        }

        SkipMisplacedCaseMarks(children);
        return new SyntaxNode(SyntaxKind.ChoiceCase, children);
    }

    private SyntaxNode ParseMatch()
    {
        SyntaxToken keyword = Take();
        SyntaxElement scrutinee = ParseExpression();
        var children = new List<SyntaxElement> { keyword, scrutinee };
        TakeLineBeforeBrace(children);
        children.Add(Kind == TokenKind.OpenBrace ? OwnStatement(ParseMatchBody) : ParseMatchBody());
        return new SyntaxNode(SyntaxKind.MatchExpression, children);
    }

    private SyntaxNode ParseMatchBody()
    {
        if (!EnterNesting())
        {
            SyntaxNode deep = SkipTooDeep();
            LeaveNesting();
            return deep;
        }

        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { open };
        if (open.IsMissing && !LooksLikeMatchArm())
        {
            LeaveNesting();
            return new SyntaxNode(SyntaxKind.MatchBody, children);
        }

        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                if (!open.IsMissing || BracesNeedOpen)
                {
                    children.Add(Take());
                }

                break;
            }

            if (open.IsMissing && !LooksLikeMatchArm()
                && !(BracesNeedOpen && Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.CloseBrace))
            {
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            if (Kind == TokenKind.EndOfFile || (IsItemStart() && Kind != TokenKind.UseKeyword))
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                break;
            }

            OwnStatement(() =>
            {
                children.Add(ParseArm());
                if (open.IsMissing && Kind == TokenKind.Comma && TokenFacts.ClosesTextHole(PeekKind(1)))
                {
                    children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]));
                }

                if (!open.IsMissing || !TokenFacts.ClosesTextHole(Kind))
                {
                    EndArm(children);
                }
            });
        }

        LeaveNesting();
        return new SyntaxNode(SyntaxKind.MatchBody, children);
    }

    private bool LooksLikeMatchArm()
    {
        int start = Kind == TokenKind.NewLine ? 1 : 0;
        Token first = TokenAt(_position + start);
        if (!IsPatternStart(first.Kind) && first.Kind != TokenKind.ElseKeyword)
        {
            return false;
        }

        int line = _file.GetLine(first.Span.Start);
        for (int i = start + 1; ; i++)
        {
            Token token = TokenAt(_position + i);
            if (_file.GetLine(token.Span.Start) != line)
            {
                return false;
            }

            if (token.Kind == TokenKind.FatArrow)
            {
                return true;
            }

            if (!IsPatternStart(token.Kind) && token.Kind is not (TokenKind.OpenParen or TokenKind.CloseParen or TokenKind.Comma or TokenKind.Dot))
            {
                return false;
            }
        }
    }

    private void EndArm(List<SyntaxElement> children)
    {
        if (AtEndOfStatement)
        {
            return;
        }

        if (Kind == TokenKind.Comma)
        {
            SyntaxToken comma = Take();
            Report(
                DiagnosticCodes.CommaAfterArm,
                comma.Span,
                "The arms of a 'match' are written one per line; no comma is needed after an arm.",
                fix: new SuggestedFix("Delete the comma", [new TextEdit(new SourceLocation(_file, comma.Span), string.Empty)], isMachineSafe: true));
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [comma]));
            if (AtEndOfStatement || _file.Text.AsSpan(comma.Span.End, Current.Span.Start - comma.Span.End).Contains('\n'))
            {
                return;
            }
        }

        children.Add(SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, $"Each arm of a 'match' is on a line of its own; {DescribeCurrent()} starts something else on the same line."));
    }

    private SyntaxNode ParseArm()
    {
        var children = new List<SyntaxElement>();
        if (Kind == TokenKind.ElseKeyword)
        {
            children.Add(Take());
        }
        else
        {
            SyntaxNode pattern = ParsePattern();
            if (Kind == TokenKind.CloseParen && PeekKind(1) == TokenKind.FatArrow)
            {
                Report(DiagnosticCodes.MissingToken, pattern.Span, "This pattern has a closing ')' but no opening '('. Add '(' before the first field pattern.");
                pattern = new SyntaxNode(SyntaxKind.SkippedTokens, [pattern, Take()]);
                ResumeLinesAfterMissingClose();
            }

            children.Add(pattern);
        }

        children.Add(Expect(TokenKind.FatArrow));
        if (Kind == TokenKind.OpenBrace)
        {
            children.Add(ParseBlock());
        }
        else if (AtEndOfStatement)
        {
            int position = MissingPosition();
            Report(DiagnosticCodes.ExpectedExpression, new TextSpan(position, 0), $"A value or statement is missing after '=>'; found {DescribeCurrent()}.");
            children.Add(new SyntaxNode(SyntaxKind.ExpressionStatement, [new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, position)])]));
        }
        else
        {
            children.Add(ParseStatement(children));
        }

        return new SyntaxNode(SyntaxKind.MatchArm, children);
    }

    private static bool IsPatternStart(TokenKind kind) => kind is
        TokenKind.Underscore or TokenKind.Name or TokenKind.TypeName or TokenKind.IntegerLiteral or TokenKind.Minus
        or TokenKind.TextLiteral or TokenKind.TrueKeyword or TokenKind.FalseKeyword or TokenKind.FloatLiteral or TokenKind.TextStart;

    private SyntaxNode ParsePattern()
    {
        switch (Kind)
        {
            case TokenKind.Name when PeekKind(1) == TokenKind.Dot && PeekKind(2) == TokenKind.TypeName:
            {
                var prefix = new List<SyntaxElement> { Take(), Take() };
                if (PeekKind(1) == TokenKind.Dot && PeekKind(2) == TokenKind.TypeName)
                {
                    prefix.Add(Take());
                    prefix.Add(Take());
                }

                var prefixSpan = TextSpan.FromBounds(prefix[0].Span.Start, prefix[^1].Span.End);
                string caseName = TextOf(Current);
                string qualifier = _file.Text.Substring(prefixSpan.Start, prefixSpan.Length);
                Report(
                    DiagnosticCodes.UnexpectedToken,
                    prefixSpan,
                    $"A case in a 'match' pattern is written by its bare name, '{caseName}', without '{qualifier}'.",
                    fix: new SuggestedFix(
                        $"Remove '{qualifier}'",
                        [new TextEdit(new SourceLocation(_file, prefixSpan), string.Empty)],
                        isMachineSafe: false));
                SyntaxNode bareCase = ParseCasePattern();
                return new SyntaxNode(SyntaxKind.Pattern, [new SyntaxNode(SyntaxKind.SkippedTokens, prefix), .. bareCase.Children]);
            }
            case TokenKind.Underscore:
            case TokenKind.Name:
            case TokenKind.TextLiteral:
            case TokenKind.TrueKeyword:
            case TokenKind.FalseKeyword:
                return new SyntaxNode(SyntaxKind.Pattern, [Take()]);
            case TokenKind.IntegerLiteral:
                return new SyntaxNode(SyntaxKind.Pattern, [TakeWholeNumber(negated: false)]);
            case TokenKind.Minus when PeekKind(1) == TokenKind.IntegerLiteral:
                SyntaxToken minus = Take();
                return new SyntaxNode(SyntaxKind.Pattern, [minus, TakeWholeNumber(negated: true)]);
            case TokenKind.TypeName:
                return ParseCasePattern();
            case TokenKind.FloatLiteral:
                SyntaxToken real = Take();
                Report(DiagnosticCodes.ExpectedPattern, real.Span, "A decimal (Float) cannot be a pattern, because decimals are rarely exactly equal; use a name and an 'if' instead.");
                return new SyntaxNode(SyntaxKind.SkippedTokens, [real]);
            case TokenKind.TextStart:
                int start = Current.Span.Start;
                SyntaxNode text = ParseText();
                Report(DiagnosticCodes.ExpectedPattern, TextSpan.FromBounds(start, Math.Max(start, text.Span.End)), "A text with inserted values cannot be a pattern; a pattern text is fixed, as in \"tea\".");
                return new SyntaxNode(SyntaxKind.SkippedTokens, [text]);
            default:
                int position = MissingPosition();
                Report(DiagnosticCodes.ExpectedPattern, new TextSpan(position, 0), $"A pattern is missing here; found {DescribeCurrent()}.");
                return new SyntaxNode(SyntaxKind.Pattern, [SyntaxToken.Missing(TokenKind.Underscore, position)]);
        }
    }

    private SyntaxToken TakeWholeNumber(bool negated)
    {
        SyntaxToken number = Take();
        if (number.Token.IntegerValue == SmallestIntMagnitude && !negated && !number.Token.IsMalformed)
        {
            Report(
                DiagnosticCodes.WholeNumberTooBig,
                number.Span,
                "This whole number does not fit in 64 bits; the largest Int is 9223372036854775807.");
        }

        return number;
    }

    private SyntaxNode ParseCasePattern()
    {
        var children = new List<SyntaxElement> { Take() };
        if (Kind != TokenKind.OpenParen)
        {
            return new SyntaxNode(SyntaxKind.Pattern, children);
        }

        if (!EnterNesting())
        {
            children.Add(SkipTooDeep());
            LeaveNesting();
            return new SyntaxNode(SyntaxKind.Pattern, children);
        }

        SyntaxToken open = Take();
        var inner = new List<SyntaxElement> { open };
        ParseSeparated(inner, TokenKind.CloseParen, ParsePattern, IsPatternStart);
        inner.Add(Expect(TokenKind.CloseParen, open));
        children.Add(new SyntaxNode(SyntaxKind.PatternList, inner));
        LeaveNesting();
        return new SyntaxNode(SyntaxKind.Pattern, children);
    }
}
