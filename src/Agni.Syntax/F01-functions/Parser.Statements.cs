using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseBlock(bool endsAtElse = false)
    {
        bool outerCondition = _inCondition;
        _inCondition = false;
        SyntaxNode block = ParseBlockBody(endsAtElse);
        _inCondition = outerCondition;
        return block;
    }

    private SyntaxNode ParseBlockBody(bool endsAtElse)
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
        bool outerEndsAtElse = _blockEndsAtElse;
        _blockEndsAtElse = endsAtElse;
        OwnStatement(() =>
        {
            _statementBroken = open.IsMissing;
            ParseStatementsUntilClose(children, open);
        });
        _blockEndsAtElse = outerEndsAtElse;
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

            if (Kind == TokenKind.ElseKeyword && _blockEndsAtElse)
            {
                children.Add(MissingBraceBeforeElse(open));
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            OwnStatement(() => AtStatementStart(() =>
            {
                children.Add(ParseStatement());
                EndStatement(children);
                return true;
            }));
        }
    }

    private SyntaxToken MissingBraceBeforeElse(SyntaxToken open)
    {
        int position = MissingPosition();
        var at = new TextSpan(position, 0);
        IReadOnlyList<RelatedLocation>? related = open.IsMissing
            ? null
            : [new RelatedLocation(new SourceLocation(_file, open.Span), "'{' opened here")];
        var fix = new SuggestedFix("Add '}' before 'else'", [new TextEdit(new SourceLocation(_file, new TextSpan(Current.Span.Start, 0)), "} ")], false);
        Report(
            DiagnosticCodes.MissingClosingBracket,
            at,
            "'}' is missing here; found 'else'. The block before 'else' must be closed first.",
            related,
            fix);
        return SyntaxToken.Missing(TokenKind.CloseBrace, position);
    }

    private void EndStatement(List<SyntaxElement> into)
    {
        if (AtEndOfStatement || IsItemStart() || (Kind == TokenKind.ElseKeyword && _blockEndsAtElse))
        {
            return;
        }

        if (IsStatementStart(Kind))
        {
            if (NextTokenOnNewLine())
            {
                return;
            }

            if (_lastErrorTokenIndex == _position)
            {
                _statementBroken = true;
                into.Add(SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, string.Empty));
                return;
            }

            int lineStart = LineStartOf(Current.Span.Start);
            if (lineStart == _secondStatementLineStart)
            {
                _statementBroken = true;
                into.Add(SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, string.Empty));
                return;
            }

            if (Kind is TokenKind.AwaitKeyword or TokenKind.FrozenKeyword or TokenKind.NotKeyword
                && PeekKind(1) is TokenKind.NewLine or TokenKind.EndOfFile)
            {
                Report(
                    DiagnosticCodes.ExpectedEndOfLine,
                    Current.Span,
                    $"{DescribeCurrent()} is written in front of the value it applies to, not after it, as in 'await load()' or 'not done'.");
                into.Add(SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, string.Empty));
                return;
            }

            _secondStatementLineStart = lineStart;
            Report(
                DiagnosticCodes.ExpectedEndOfLine,
                Current.Span,
                $"A statement ends at the end of its line; {DescribeCurrent()} starts a second statement on the same line.",
                fix: StartOnNewLineFix());
            return;
        }

        into.Add(SkipRestOfLine(DiagnosticCodes.UnexpectedToken, $"Unexpected {DescribeCurrent()} after the end of the statement."));
    }

    private int LineStartOf(int offset)
    {
        int lineStart = offset;
        while (lineStart > 0 && _file.Text[lineStart - 1] is not ('\n' or '\r'))
        {
            lineStart--;
        }

        return lineStart;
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
            AddBindingName(children, "a 'let' value");
        }

        FinishBinding(children);
        return new SyntaxNode(SyntaxKind.LetStatement, children);
    }

    private SyntaxNode ParseVar()
    {
        var children = new List<SyntaxElement> { Take() };
        AddBindingName(children, "a 'var' variable");
        FinishBinding(children);
        return new SyntaxNode(SyntaxKind.VarStatement, children);
    }

    private SyntaxToken ExpectNameOrUnderscore() => Kind == TokenKind.Underscore ? Take() : ExpectName();

    private void AddBindingName(List<SyntaxElement> children, string what)
    {
        if (!TryTakeReservedWordAsName(children, what, TokenKind.Equal, TokenKind.Colon))
        {
            children.Add(ExpectNameOrUnderscore());
        }
    }

    private bool TryTakeReservedWordAsName(List<SyntaxElement> children, string what, params TokenKind[] followers)
    {
        if (!TokenFacts.IsKeyword(Kind) || !followers.Contains(PeekKind(1)))
        {
            return false;
        }

        int position = MissingPosition();
        SyntaxToken word = Take();
        string text = TextOf(word.Token);
        string message = TokenFacts.IsBuiltInName(word.Kind)
            ? $"'{text}' is one of Agni's built-in names (true, false, result, old, value), so it cannot name {what}. Choose another name that says what it holds."
            : $"'{text}' is a reserved word in Agni, so it cannot name {what}. Choose another name.";
        Report(DiagnosticCodes.MissingToken, new TextSpan(position, 0), message);
        if (TokenFacts.IsBuiltInName(word.Kind))
        {
            _reservedDeclared.Add(text);
        }

        children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [word]));
        children.Add(SyntaxToken.Missing(TokenKind.Name, word.Span.End));
        return true;
    }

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
        var children = new List<SyntaxElement> { Take(), ParseCondition() };
        ParseLoopPromises(children);
        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.WhileStatement, children);
    }

    private SyntaxNode ParseFor()
    {
        var children = new List<SyntaxElement> { Take() };
        if (Kind == TokenKind.OpenParen)
        {
            children.Add(new SyntaxNode(SyntaxKind.LetNameList, [Take(), ExpectNameOrUnderscore(), Expect(TokenKind.Comma), ExpectNameOrUnderscore(), Expect(TokenKind.CloseParen)]));
        }
        else
        {
            children.Add(ExpectNameOrUnderscore());
        }

        children.Add(Expect(TokenKind.InKeyword));
        children.Add(ParseCondition());
        ParseLoopPromises(children);
        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.ForStatement, children);
    }

    private void ParseLoopPromises(List<SyntaxElement> children)
    {
        while (Kind is TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(ParseLoopPromise());
        }
    }

    private SyntaxNode ParseLoopPromise() =>
        OwnStatement(() => new SyntaxNode(SyntaxKind.LoopPromise, [Take(), ParseExpression()]));

    private SyntaxNode ParseExpressionOrAssignment()
    {
        SyntaxElement target = ParseExpression();
        if (Kind is TokenKind.Equal or TokenKind.PlusEqual or TokenKind.MinusEqual or TokenKind.StarEqual
            or TokenKind.SlashEqual or TokenKind.PercentEqual)
        {
            if (!IsPlace(target) && target is not SyntaxNode { Kind: SyntaxKind.SkippedTokens })
            {
                Report(
                    DiagnosticCodes.CannotAssign,
                    target.Span,
                    "Only a name, a field such as 'order.total' or an element such as 'prices[i]' can be changed with '=' or '+=' and the like.");
            }

            SyntaxToken op = Take();
            return new SyntaxNode(SyntaxKind.AssignmentStatement, [target, op, ParseExpression()]);
        }

        if (target is SyntaxNode { Kind: SyntaxKind.NameExpression } && IsExpressionStart(Kind) && !NextTokenOnNewLine())
        {
            SyntaxNode rest = SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, "A statement ends at the end of its line; check the statement keyword.");
            return new SyntaxNode(SyntaxKind.SkippedTokens, [target, rest]);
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
