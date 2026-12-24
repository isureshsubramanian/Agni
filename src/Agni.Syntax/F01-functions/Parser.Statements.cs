using System.Globalization;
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

        SyntaxNode? wrongOpen = null;
        SyntaxToken open;
        if (Kind is TokenKind.OpenParen or TokenKind.OpenBracket && RestOfLineIsBlank(Current.Span.End))
        {
            open = SyntaxToken.Missing(TokenKind.OpenBrace, Current.Span.Start);
            Report(
                DiagnosticCodes.MissingToken,
                Current.Span,
                $"A block starts with '{{', not {DescribeCurrent()}.",
                fix: new SuggestedFix("Write '{'", [new TextEdit(new SourceLocation(_file, Current.Span), "{")], false));
            wrongOpen = new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]);
            ResumeLinesAfterMissingClose();
        }
        else
        {
            open = Expect(TokenKind.OpenBrace);
        }

        var children = new List<SyntaxElement> { open };
        if (wrongOpen is not null)
        {
            children.Add(wrongOpen);
        }

        bool recoverMissingOpen = open.IsMissing && wrongOpen is null;
        bool recoverIndented = recoverMissingOpen && (Kind == TokenKind.NewLine || NextTokenOnNewLine());
        bool recoverSameLine = recoverMissingOpen && BracesNeedOpen && KindLaterOnLine(kind => kind == TokenKind.CloseBrace);
        if (recoverMissingOpen && !recoverIndented && !recoverSameLine)
        {
            children.Add(SyntaxToken.Missing(TokenKind.CloseBrace, MissingPosition()));
            LeaveNesting();
            return new SyntaxNode(SyntaxKind.Block, children);
        }

        bool outerEndsAtElse = _blockEndsAtElse;
        _blockEndsAtElse = endsAtElse;
        OwnStatement(() =>
        {
            _statementBroken = open.IsMissing;
            ParseStatementsUntilClose(children, open, recoverIndented);
        });
        _blockEndsAtElse = outerEndsAtElse;
        LeaveNesting();
        return new SyntaxNode(SyntaxKind.Block, children);
    }

    private void ParseStatementsUntilClose(List<SyntaxElement> children, SyntaxToken open, bool recoverIndented)
    {
        while (true)
        {
            if (recoverIndented && (Kind == TokenKind.EndOfFile || StartsNewStatementLine())
                && !(Kind == TokenKind.CloseBrace && BracesNeedOpen && IndentOfLineAt(Current.Span.Start) == _statementIndent))
            {
                children.Add(SyntaxToken.Missing(TokenKind.CloseBrace, MissingPosition()));
                break;
            }

            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                break;
            }

            if (Kind == TokenKind.EndOfFile || (IsItemStart() && Kind != TokenKind.UseKeyword))
            {
                children.Add(!open.IsMissing && UnclosedInnerBlock(children) is { } inner
                    ? MissingInnerClose(inner)
                    : Missing(TokenKind.CloseBrace, open));
                break;
            }

            if (Kind == TokenKind.ElseKeyword && _blockEndsAtElse)
            {
                children.Add(open.IsMissing ? SyntaxToken.Missing(TokenKind.CloseBrace, MissingPosition()) : MissingBraceBeforeElse(open));
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            OwnStatement(() => AtStatementStart(() =>
            {
                children.Add(ParseStatement(children));
                EndStatement(children);
                return true;
            }));
        }
    }

    private SyntaxNode? UnclosedInnerBlock(List<SyntaxElement> children)
    {
        foreach (SyntaxNode block in children.OfType<SyntaxNode>().SelectMany(static n => n.DescendantNodesAndSelf()).Where(static n => n.Kind == SyntaxKind.Block))
        {
            if (block.Children.Count < 2 || block.Children[0] is not SyntaxToken { Kind: TokenKind.OpenBrace, IsMissing: false } opening
                || block.Children[^1] is not SyntaxToken { Kind: TokenKind.CloseBrace, IsMissing: false } closing
                || !StartsItsLine(closing.Span.Start))
            {
                continue;
            }

            if (IndentOfLineAt(closing.Span.Start) < IndentOfLineAt(opening.Span.Start))
            {
                return block;
            }
        }

        return null;
    }

    private bool StartsItsLine(int offset)
    {
        int at = offset;
        while (at > 0 && _file.Text[at - 1] is ' ' or '\t')
        {
            at--;
        }

        return at == 0 || _file.Text[at - 1] is '\n' or '\r';
    }

    private int LineStartAt(int offset)
    {
        int at = offset;
        while (at > 0 && _file.Text[at - 1] is not ('\n' or '\r'))
        {
            at--;
        }

        return at;
    }

    private SyntaxToken MissingInnerClose(SyntaxNode block)
    {
        var opening = (SyntaxToken)block.Children[0];
        var closing = (SyntaxToken)block.Children[^1];
        int indent = IndentOfLineAt(opening.Span.Start);
        int openLineStart = LineStartAt(opening.Span.Start);
        string indentText = _file.Text.Substring(openLineStart, indent);
        int position = LineStartAt(closing.Span.Start);
        foreach (SyntaxNode statement in block.Children.OfType<SyntaxNode>())
        {
            if (StartsItsLine(statement.Span.Start) && IndentOfLineAt(statement.Span.Start) <= indent)
            {
                position = LineStartAt(statement.Span.Start);
                break;
            }
        }

        string newLine = _file.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        int openLine = _file.GetPosition(opening.Span.Start).Line;
        int beforeLine = _file.GetPosition(position).Line;
        var at = new TextSpan(position, 0);
        SuggestedFix? fix = BracesNeedClose
            ? new SuggestedFix("Add '}'", [new TextEdit(new SourceLocation(_file, at), indentText + "}" + newLine)], false)
            : null;
        Report(
            DiagnosticCodes.MissingClosingBracket,
            at,
            string.Create(CultureInfo.InvariantCulture, $"'}}' is missing: the block opened on line {openLine} is never closed, because the '}}' on line {_file.GetPosition(closing.Span.Start).Line} closes it instead of the block around it. Going by the indentation, the block ends before line {beforeLine}."),
            [new RelatedLocation(new SourceLocation(_file, opening.Span), "'{' opened here")],
            fix);
        return SyntaxToken.Missing(TokenKind.CloseBrace, MissingPosition());
    }

    private SyntaxToken MissingBraceBeforeElse(SyntaxToken open)
    {
        int position = MissingPosition();
        var at = new TextSpan(position, 0);
        IReadOnlyList<RelatedLocation>? related = open.IsMissing
            ? null
            : [new RelatedLocation(new SourceLocation(_file, open.Span), "'{' opened here")];
        SuggestedFix? fix = BracesNeedClose
            ? new SuggestedFix("Add '}' before 'else'", [new TextEdit(new SourceLocation(_file, new TextSpan(Current.Span.Start, 0)), "} ")], false)
            : null;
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

        if (Kind == TokenKind.Equal && into.Count > 0 && into[^1] is SyntaxNode { Kind: SyntaxKind.AssertStatement })
        {
            ReportEqualMeantAsComparison("'assert' checks a condition");
        }

        into.Add(SkipRestOfLine(DiagnosticCodes.UnexpectedToken, $"Unexpected {DescribeCurrent()} after the end of the statement.{OperatorWordHint()}"));
    }

    private void ReportEqualMeantAsComparison(string where) =>
        Report(
            DiagnosticCodes.UnexpectedToken,
            Current.Span,
            $"{where}, so '=' (which gives a variable a new value) cannot be used here. To compare two values, write '=='.",
            fix: new SuggestedFix("Write '==' instead of '='", [new TextEdit(new SourceLocation(_file, Current.Span), "==")], false));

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

    private SyntaxNode ParseStatement(List<SyntaxElement> siblings)
    {
        if (Kind == TokenKind.ElseKeyword && PeekKind(1) is TokenKind.LetKeyword or TokenKind.VarKeyword
            && _file.GetLine(Current.Span.End) == _file.GetLine(TokenAt(_position + 1).Span.Start))
        {
            Report(DiagnosticCodes.ExpectedStatement, Current.Span, "'else' belongs after an 'if' block. Remove it before this binding.");
            siblings.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]));
        }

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
                return new SyntaxNode(SyntaxKind.YieldStatement, [Take(), ParseExpression()]);
            case TokenKind.WithKeyword:
                return ParseWith(SyntaxKind.WithStatement);
            case TokenKind.CalcKeyword:
                return ParseCalc();
            case TokenKind.Question:
                return ParseHole();
            case TokenKind.OpenBrace:
                return ParseStrayBlock();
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

    private SyntaxNode ParseStrayBlock()
    {
        int start = Current.Span.Start;
        Report(
            DiagnosticCodes.ExpectedStatement,
            Current.Span,
            "A statement cannot start with '{'; a block in '{ }' belongs to a function, 'if', 'while', 'for' or 'match'. Remove the extra '{' or write the line that should open it.",
            fix: new SuggestedFix("Remove the extra '{'", [new TextEdit(new SourceLocation(_file, new TextSpan(start, 1)), string.Empty)], false));
        if (_position > 0 && LastRealTokenBefore(start) == '{')
        {
            return new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]);
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, [ParseBlock()]);
    }

    private bool RestOfLineIsBlank(int offset)
    {
        string text = _file.Text;
        int i = offset;
        while (i < text.Length && text[i] is ' ' or '\t' or '\r')
        {
            i++;
        }

        return i >= text.Length || text[i] == '\n' || (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/');
    }

    private char LastRealTokenBefore(int offset)
    {
        int i = offset - 1;
        while (i >= 0 && char.IsWhiteSpace(_file.Text[i]))
        {
            i--;
        }

        return i >= 0 ? _file.Text[i] : '\0';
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
            children.Add(ParseLetPattern());
            FinishLetPattern(children);
            return new SyntaxNode(SyntaxKind.LetStatement, children);
        }

        AddBindingName(children, "a 'let' value");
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
        SyntaxNode block = ParseBlock();
        children.Add(block);
        if (block.FirstToken.IsMissing && TakeSameLineRemainder() is { } rest)
        {
            children.Add(rest);
        }

        return new SyntaxNode(SyntaxKind.WhileStatement, children);
    }

    private SyntaxNode ParseFor()
    {
        SyntaxToken forKeyword = Take();
        var children = new List<SyntaxElement> { forKeyword };
        if (IsCStyleForHeader(out int headerTokenCount))
        {
            Token firstHeaderToken = Current;
            Token lastHeaderToken = TokenAt(_position + headerTokenCount - 1);
            var headerSpan = TextSpan.FromBounds(firstHeaderToken.Span.Start, Math.Max(firstHeaderToken.Span.Start, lastHeaderToken.Span.End));
            _suppressedSemicolonRanges.Add(headerSpan);
            Report(
                DiagnosticCodes.UnexpectedToken,
                headerSpan,
                "Agni has no C-style 'for' loop; loop over a range with 'for i in 0..n { ... }', or use 'while'.");
            var skippedHeader = new List<SyntaxElement>(headerTokenCount);
            for (int i = 0; i < headerTokenCount; i++)
            {
                skippedHeader.Add(Take());
            }

            int missingAt = MissingPosition();
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skippedHeader));
            children.Add(SyntaxToken.Missing(TokenKind.Name, missingAt));
            children.Add(SyntaxToken.Missing(TokenKind.InKeyword, missingAt));
            children.Add(new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, missingAt)]));
            children.Add(ParseBlock());
            return new SyntaxNode(SyntaxKind.ForStatement, children);
        }

        if (Kind == TokenKind.OpenParen)
        {
            children.Add(new SyntaxNode(SyntaxKind.LetNameList, [Take(), ExpectNameOrUnderscore(), Expect(TokenKind.Comma), ExpectNameOrUnderscore(), Expect(TokenKind.CloseParen)]));
        }
        else
        {
            children.Add(ExpectNameOrUnderscore());
        }

        children.Add(Expect(TokenKind.InKeyword));
        children.Add(ParseCondition(allowSemicolonBeforeBlock: true));
        ParseLoopPromises(children);
        if (IsSemicolon(Current) && PeekKind(1) == TokenKind.OpenBrace)
        {
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]));
        }

        SyntaxNode body = ParseBlock();
        children.Add(body);
        if (body.FirstToken.IsMissing && TakeSameLineRemainder() is { } trailing)
        {
            children.Add(trailing);
        }

        return new SyntaxNode(SyntaxKind.ForStatement, children);
    }

    private bool IsCStyleForHeader(out int count)
    {
        count = 0;
        if (Kind == TokenKind.OpenParen
            && PeekKind(1) is TokenKind.Name or TokenKind.TypeName or TokenKind.Underscore
            && PeekKind(2) == TokenKind.Comma)
        {
            return false;
        }

        int semicolons = 0;
        bool hasCStyleBinding = false;
        bool hasInKeyword = false;
        int depth = 0;
        for (int i = _position; ; i++)
        {
            Token token = TokenAt(i);
            if (token.Kind == TokenKind.EndOfFile
                || (depth == 0 && token.Kind is TokenKind.OpenBrace or TokenKind.NewLine))
            {
                count = i - _position;
                if (hasInKeyword && semicolons == 1 && token.Kind == TokenKind.OpenBrace
                    && count > 0 && IsSemicolon(TokenAt(i - 1)))
                {
                    return false;
                }

                return count > 0 && (semicolons > 0 || (hasCStyleBinding && !hasInKeyword));
            }

            if (IsSemicolon(token))
            {
                semicolons++;
            }
            else if (token.Kind is TokenKind.VarKeyword or TokenKind.LetKeyword)
            {
                hasCStyleBinding = true;
            }
            else if (token.Kind == TokenKind.InKeyword && depth == 0)
            {
                hasInKeyword = true;
            }
            else if (IsOpening(token.Kind))
            {
                depth++;
            }
            else if (IsClosing(token.Kind))
            {
                if (depth == 0)
                {
                    count = i - _position;
                    return count > 0 && (semicolons > 0 || (hasCStyleBinding && !hasInKeyword));
                }

                depth--;
            }
        }
    }

    private bool IsSemicolon(Token token) =>
        token.Kind == TokenKind.Unknown && token.Span.Length == 1 && _file.Text[token.Span.Start] == ';';

    private void ParseLoopPromises(List<SyntaxElement> children)
    {
        while (Kind is TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(ParseLoopPromise());
        }
    }

    private SyntaxNode ParseLoopPromise() => OwnStatement(() =>
    {
        SyntaxToken keyword = Take();
        if (keyword.Kind == TokenKind.InvariantKeyword && Kind == TokenKind.Name
            && PeekKind(1) is TokenKind.Name or TokenKind.TypeName && PeekKind(2) == TokenKind.InKeyword
            && CloseWord(TextOf(Current), QuantifierWords) is { } quantifier
            && KindLaterOnLine(kind => kind == TokenKind.Colon))
        {
            ReportKeywordTypo(DiagnosticCodes.UnexpectedToken, quantifier);
        }

        SyntaxElement condition = ParseExpression();
        if (keyword.Kind == TokenKind.InvariantKeyword && Kind == TokenKind.Equal && !NextTokenOnNewLine())
        {
            ReportEqualMeantAsComparison("An invariant is a condition");
            condition = new SyntaxNode(SyntaxKind.SkippedTokens, [condition, Take(), ParseExpression()]);
        }

        return new SyntaxNode(SyntaxKind.LoopPromise, [keyword, condition]);
    });

    private static readonly string[] QuantifierWords = ["exists", "forall"];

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
            if (CloseWord(_file.Text.Substring(target.Span.Start, target.Span.Length), StatementWords) is { } word)
            {
                Report(
                    DiagnosticCodes.ExpectedEndOfLine,
                    target.Span,
                    $"'{_file.Text.Substring(target.Span.Start, target.Span.Length)}' is not a word Agni knows here. Did you mean '{word}'?",
                    fix: new SuggestedFix($"Write '{word}'", [new TextEdit(new SourceLocation(_file, target.Span), word)], false));
            }

            SyntaxNode rest = SkipRestOfLine(DiagnosticCodes.ExpectedEndOfLine, "A statement ends at the end of its line; check the statement keyword.");
            return new SyntaxNode(SyntaxKind.SkippedTokens, [target, rest]);
        }

        return new SyntaxNode(SyntaxKind.ExpressionStatement, [target]);
    }

    private static readonly string[] StatementWords = ["let", "var", "return", "assert", "while", "for", "if", "match", "mut", "break", "continue"];

    private static readonly string[] OperatorWords = ["and", "or", "not", "in"];

    private string OperatorWordHint() =>
        Kind is TokenKind.Name or TokenKind.TypeName && CloseWord(TextOf(Current), OperatorWords) is { } word
            ? $" Did you mean '{word}'?"
            : string.Empty;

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
