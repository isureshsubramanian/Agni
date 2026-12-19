using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseBlock()
    {
        if (!EnterNesting())
        {
            var deep = new List<SyntaxElement>();
            deep.AddRange(TakeBalanced(stopAfterClosing: TokenKind.CloseBrace));
            if (!_reportedTooDeep)
            {
                _reportedTooDeep = true;
                Report(DiagnosticCodes.NestingTooDeep, new TextSpan(MissingPosition(), 0), $"Blocks are nested more than {MaxNesting} levels deep; the parser skipped the innermost block.");
            }

            if (deep.Count == 0)
            {
                deep.Add(SyntaxToken.Missing(TokenKind.OpenBrace, MissingPosition()));
            }

            LeaveNesting();
            return new SyntaxNode(SyntaxKind.SkippedTokens, deep);
        }

        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { open };
        OwnStatement(() =>
        {
            _statementBroken = open.IsMissing;
            ParseStatementsUntilClose(children, open);
        });
        LeaveNesting();
        return new SyntaxNode(SyntaxKind.Block, children);
    }

    private void ParseStatementsUntilClose(List<SyntaxElement> children, SyntaxToken open)
    {
        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                break;
            }

            if (Kind == TokenKind.EndOfFile || (IsItemStart() && Kind != TokenKind.UseKeyword))
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            OwnStatement(() =>
            {
                children.Add(ParseStatement());
                EndStatement(children);
            });
        }
    }

    private void EndStatement(List<SyntaxElement> into)
    {
        if (AtEndOfStatement || IsItemStart())
        {
            return;
        }

        if (IsStatementStart(Kind))
        {
            if (_lastErrorTokenIndex == _position || NextTokenOnNewLine())
            {
                return;
            }

            Report(
                DiagnosticCodes.ExpectedEndOfLine,
                Current.Span,
                $"A statement ends at the end of its line; {DescribeCurrent()} starts a second statement on the same line.",
                fix: StartOnNewLineFix());
            return;
        }

        into.Add(SkipRestOfLine(DiagnosticCodes.UnexpectedToken, $"Unexpected {DescribeCurrent()} after the end of the statement."));
    }

    private SuggestedFix? StartOnNewLineFix()
    {
        string text = _file.Text;
        int from = Math.Min(_lastRealEnd, Current.Span.Start);
        int to = Current.Span.Start;
        for (int i = from; i < to; i++)
        {
            if (text[i] is not (' ' or '\t'))
            {
                return null;
            }
        }

        int lineStart = from;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        int indentEnd = lineStart;
        while (indentEnd < text.Length && text[indentEnd] is ' ' or '\t')
        {
            indentEnd++;
        }

        bool certain = Kind is TokenKind.LetKeyword or TokenKind.VarKeyword or TokenKind.ReturnKeyword or TokenKind.BreakKeyword
            or TokenKind.ContinueKeyword or TokenKind.AssertKeyword or TokenKind.WhileKeyword or TokenKind.ForKeyword or TokenKind.IfKeyword;
        string replacement = "\n" + text[lineStart..indentEnd];
        return new SuggestedFix("Start it on a new line", [new TextEdit(new SourceLocation(_file, TextSpan.FromBounds(from, to)), replacement)], certain);
    }

    private static bool IsStatementKeyword(TokenKind kind) =>
        kind is TokenKind.LetKeyword or TokenKind.VarKeyword or TokenKind.ReturnKeyword or TokenKind.BreakKeyword
            or TokenKind.ContinueKeyword or TokenKind.AssertKeyword or TokenKind.WhileKeyword or TokenKind.ForKeyword
            or TokenKind.YieldKeyword or TokenKind.WithKeyword or TokenKind.CalcKeyword;

    private static bool IsStatementStart(TokenKind kind) =>
        kind is TokenKind.LetKeyword or TokenKind.VarKeyword or TokenKind.ReturnKeyword or TokenKind.BreakKeyword
            or TokenKind.ContinueKeyword or TokenKind.AssertKeyword or TokenKind.WhileKeyword or TokenKind.ForKeyword
            or TokenKind.MutKeyword or TokenKind.YieldKeyword or TokenKind.WithKeyword or TokenKind.CalcKeyword
        || IsExpressionStart(kind);

    private SyntaxNode ParseStatement()
    {
        switch (Kind)
        {
            case TokenKind.LetKeyword:
                return ParseLet();
            case TokenKind.VarKeyword:
                return ParseVar();
            case TokenKind.ReturnKeyword:
                SyntaxToken returnKeyword = Take();
                return AtEndOfStatement
                    ? new SyntaxNode(SyntaxKind.ReturnStatement, [returnKeyword])
                    : new SyntaxNode(SyntaxKind.ReturnStatement, [returnKeyword, ParseExpression()]);
            case TokenKind.BreakKeyword:
                return new SyntaxNode(SyntaxKind.BreakStatement, [Take()]);
            case TokenKind.ContinueKeyword:
                return new SyntaxNode(SyntaxKind.ContinueStatement, [Take()]);
            case TokenKind.AssertKeyword:
                return new SyntaxNode(SyntaxKind.AssertStatement, [Take(), ParseExpression()]);
            case TokenKind.WhileKeyword:
                return ParseWhile();
            case TokenKind.ForKeyword:
                return ParseFor();
            case TokenKind.MutKeyword:
                return new SyntaxNode(SyntaxKind.MutCallStatement, [Take(), ParsePostfixOnly()]);
            case TokenKind.YieldKeyword:
                return ParseNotYetSupportedStatement("'yield' is");
            case TokenKind.WithKeyword:
                return ParseNotYetSupportedStatement("'with' blocks are");
            case TokenKind.CalcKeyword:
                return ParseNotYetSupportedStatement("'calc' proof chains are");
            case TokenKind.Question:
                return ParseNotYetSupportedStatement("The '?' proof hole is");
            default:
                if (IsExpressionStart(Kind))
                {
                    return ParseExpressionOrAssignment();
                }

                return SkipRestOfLine(
                    DiagnosticCodes.ExpectedStatement,
                    $"A statement cannot start with {DescribeCurrent()}; the rest of the line was skipped.");
        }
    }

    private SyntaxNode ParseNotYetSupportedStatement(string what)
    {
        SyntaxToken keyword = Take();
        ReportNotYetSupported(keyword, what);
        var children = new List<SyntaxElement> { keyword };
        children.AddRange(TakeBalanced());
        return new SyntaxNode(SyntaxKind.NotYetSupported, children);
    }

    private SyntaxNode ParseLet()
    {
        var children = new List<SyntaxElement> { Take() };
        if (Kind == TokenKind.OpenParen)
        {
            SyntaxToken open = Take();
            var names = new List<SyntaxElement> { open };
            ParseSeparated(names, TokenKind.CloseParen, ExpectName, kind => kind is TokenKind.Name or TokenKind.TypeName);
            names.Add(Expect(TokenKind.CloseParen, open));
            children.Add(new SyntaxNode(SyntaxKind.LetNameList, names));
        }
        else
        {
            children.Add(ExpectNameOrUnderscore());
        }

        FinishBinding(children);
        return new SyntaxNode(SyntaxKind.LetStatement, children);
    }

    private SyntaxNode ParseVar()
    {
        var children = new List<SyntaxElement> { Take(), ExpectNameOrUnderscore() };
        FinishBinding(children);
        return new SyntaxNode(SyntaxKind.VarStatement, children);
    }

    private SyntaxToken ExpectNameOrUnderscore() => Kind == TokenKind.Underscore ? Take() : ExpectName();

    private void FinishBinding(List<SyntaxElement> children)
    {
        if (Kind == TokenKind.Colon)
        {
            children.Add(new SyntaxNode(SyntaxKind.TypeAnnotation, [Take(), ParseType()]));
        }

        children.Add(Expect(TokenKind.Equal));
        children.Add(ParseExpression());
    }

    private SyntaxNode ParseWhile()
    {
        var children = new List<SyntaxElement> { Take(), ParseExpression() };
        ParseLoopPromises(children);
        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.WhileStatement, children);
    }

    private SyntaxNode ParseFor()
    {
        var children = new List<SyntaxElement> { Take(), ExpectNameOrUnderscore(), Expect(TokenKind.InKeyword), ParseExpression() };
        ParseLoopPromises(children);
        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.ForStatement, children);
    }

    private void ParseLoopPromises(List<SyntaxElement> children)
    {
        while (Kind is TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(ParsePromise("Loop promises ('invariant', 'decreases') are"));
        }
    }

    private SyntaxNode ParseExpressionOrAssignment()
    {
        SyntaxElement target = ParseExpression();
        if (Kind is TokenKind.Equal or TokenKind.PlusEqual or TokenKind.MinusEqual or TokenKind.StarEqual
            or TokenKind.SlashEqual or TokenKind.PercentEqual)
        {
            if (!IsPlace(target))
            {
                Report(
                    DiagnosticCodes.CannotAssign,
                    target.Span,
                    "Only a name, a field such as 'order.total' or an element such as 'prices[i]' can be changed with '=' or '+=' and the like.");
            }

            SyntaxToken op = Take();
            return new SyntaxNode(SyntaxKind.AssignmentStatement, [target, op, ParseExpression()]);
        }

        return new SyntaxNode(SyntaxKind.ExpressionStatement, [target]);
    }

    private static bool IsPlace(SyntaxElement element)
    {
        while (true)
        {
            if (element is not SyntaxNode node)
            {
                return false;
            }

            switch (node.Kind)
            {
                case SyntaxKind.NameExpression:
                    return node.Children[0] is SyntaxToken { Kind: TokenKind.Name };
                case SyntaxKind.FieldAccessExpression:
                case SyntaxKind.IndexExpression:
                    element = node.Children[0];
                    break;
                default:
                    return false;
            }
        }
    }
}
