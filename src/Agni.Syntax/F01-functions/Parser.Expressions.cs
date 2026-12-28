using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private const ulong SmallestIntMagnitude = 9_223_372_036_854_775_808UL;
    private const int NotLevel = 2;
    private const int CompareLevel = 3;
    private const int RangeLevel = 4;
    private const int ProductLevel = 10;

    private static bool IsExpressionStart(TokenKind kind) => kind is
        TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.TextLiteral or TokenKind.TextStart or TokenKind.CheckedTextLiteral
        or TokenKind.Name or TokenKind.TypeName
        or TokenKind.TrueKeyword or TokenKind.FalseKeyword or TokenKind.ResultKeyword or TokenKind.ValueKeyword or TokenKind.OldKeyword
        or TokenKind.OpenParen or TokenKind.OpenBracket
        or TokenKind.Minus or TokenKind.Tilde or TokenKind.NotKeyword or TokenKind.AwaitKeyword or TokenKind.FrozenKeyword
        or TokenKind.IfKeyword or TokenKind.MatchKeyword or TokenKind.ForallKeyword or TokenKind.ExistsKeyword
        or TokenKind.ParallelKeyword or TokenKind.WithKeyword or TokenKind.FnKeyword;

    private SyntaxElement ParseExpression()
    {
        if (!EnterNesting())
        {
            SyntaxNode skipped = SkipTooDeep();
            LeaveNesting();
            return skipped;
        }

        SyntaxElement result = ParseBinary(0);
        LeaveNesting();
        return result;
    }

    private static int LevelOf(TokenKind kind) => kind switch
    {
        TokenKind.OrKeyword => 0,
        TokenKind.AndKeyword => 1,
        TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual
            or TokenKind.Greater or TokenKind.GreaterEqual => CompareLevel,
        TokenKind.DotDot => RangeLevel,
        TokenKind.Bar => 5,
        TokenKind.Caret => 6,
        TokenKind.Ampersand => 7,
        TokenKind.LessLess or TokenKind.GreaterGreater => 8,
        TokenKind.Plus or TokenKind.Minus => 9,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => ProductLevel,
        _ => -1,
    };

    private SyntaxElement ParseBinary(int level)
    {
        if (level == NotLevel)
        {
            return ParseNot();
        }

        if (level > ProductLevel)
        {
            return ParseUnary();
        }

        SyntaxElement left = ParseBinary(level + 1);
        bool chained = false;
        while (LevelHere() == level)
        {
            SyntaxToken op = Take();
            if (TakeDoubledOperator(op) is { } doubled)
            {
                left = new SyntaxNode(SyntaxKind.BinaryExpression, [left, op, doubled, ParseBinary(level + 1)]);
                chained = true;
                continue;
            }

            if (TakeStepOperator(op, left) is { } step)
            {
                SyntaxToken missing = SyntaxToken.Missing(TokenKind.Name, _lastRealEnd);
                left = new SyntaxNode(SyntaxKind.BinaryExpression, [left, op, step, new SyntaxNode(SyntaxKind.NameExpression, [missing])]);
                chained = true;
                continue;
            }

            int chainReport = -1;
            if (chained && level is CompareLevel or RangeLevel)
            {
                chainReport = _statementBroken ? -1 : _diagnostics.Count;
                Report(
                    level == CompareLevel ? DiagnosticCodes.ComparisonsDoNotChain : DiagnosticCodes.RangesDoNotChain,
                    op.Span,
                    level == CompareLevel
                        ? "Comparisons do not chain; write 'a < b and b < c' instead of 'a < b < c'."
                        : "A range has exactly two ends; 'a..b..c' is not allowed.",
                    fix: level == CompareLevel ? SplitComparisonFix(left, op) : null);
            }

            var children = new List<SyntaxElement> { left, op };
            if (op.Kind is TokenKind.Greater or TokenKind.GreaterGreater && Kind == TokenKind.NewLine && Current.IsTentative)
            {
                children.Add(Take());
            }

            if (_statementBroken && NextTokenOnNewLine())
            {
                children.Add(new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, MissingPosition())]));
                return new SyntaxNode(SyntaxKind.BinaryExpression, children);
            }

            SyntaxElement right = ParseBinary(level + 1);
            children.Add(right);
            if (chainReport >= 0 && chainReport < _diagnostics.Count && (IsBrokenElement(right) || LevelHere() == level))
            {
                MakeFixesCheckFirst(chainReport);
            }

            left = new SyntaxNode(SyntaxKind.BinaryExpression, children);
            chained = true;
        }

        return left;
    }

    private bool NextTokenOnNewLine()
    {
        int from = Math.Min(_lastRealEnd, Current.Span.Start);
        return Kind != TokenKind.NewLine && _file.Text.AsSpan(from, Current.Span.Start - from).IndexOfAny('\n', '\r') >= 0;
    }

    private bool NextIsTouching(TokenKind kind) => Kind == kind && Current.Span.Start == _lastRealEnd;

    private int LevelHere()
    {
        if (Kind is TokenKind.Ampersand or TokenKind.Bar && PeekKind(1) == Kind
            && _tokens[_position + 1].Span.Start == Current.Span.End)
        {
            return Kind == TokenKind.Ampersand ? 1 : 0;
        }

        return LevelOf(Kind);
    }

    private SyntaxNode? TakeDoubledOperator(SyntaxToken op)
    {
        if (op.Kind is not (TokenKind.Ampersand or TokenKind.Bar) || !NextIsTouching(op.Kind))
        {
            return null;
        }

        int position = _lastRealEnd;
        SyntaxToken second = Take();
        string word = op.Kind == TokenKind.Ampersand ? "and" : "or";
        string written = op.Kind == TokenKind.Ampersand ? "&&" : "||";
        var both = TextSpan.FromBounds(op.Span.Start, second.Span.End);
        Report(
            DiagnosticCodes.ExpectedExpression,
            new TextSpan(position, 0),
            $"Agni writes '{word}', not '{written}', to join two Bool values (true or false).",
            fix: new SuggestedFix($"Write '{word}'", [new TextEdit(new SourceLocation(_file, both), word)], false));
        return new SyntaxNode(SyntaxKind.SkippedTokens, [second]);
    }

    private SyntaxNode? TakeStepOperator(SyntaxToken op, SyntaxElement target)
    {
        bool plusPlus = op.Kind == TokenKind.Plus && NextIsTouching(TokenKind.Plus);
        bool minusMinus = op.Kind == TokenKind.Minus && NextIsTouching(TokenKind.Minus)
            && (PeekKind(1) is TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.CloseBrace or TokenKind.CloseParen
                || _file.Text.AsSpan(Current.Span.End, _tokens[_position + 1].Span.Start - Current.Span.End).Contains('\n'));
        if (!plusPlus && !minusMinus)
        {
            return null;
        }

        int position = _lastRealEnd;
        SyntaxToken second = Take();
        string change = plusPlus ? "+=" : "-=";
        string written = plusPlus ? "++" : "--";
        string name = target is SyntaxNode { Kind: SyntaxKind.NameExpression } named && named.FirstToken is { IsMissing: false } nameToken
            ? TextOf(nameToken.Token)
            : "i";
        Report(
            DiagnosticCodes.ExpectedExpression,
            new TextSpan(position, 0),
            $"Agni has no '{written}'; write '{name} {change} 1' to {(plusPlus ? "add 1 to" : "take 1 from")} a 'var'.");
        var skipped = new List<SyntaxElement> { second };
        while (Kind == TokenKind.Plus || Kind == TokenKind.Minus)
        {
            skipped.Add(Take());
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private static bool IsBrokenElement(SyntaxElement element) =>
        element switch
        {
            SyntaxToken token => token.IsMissing || token.Kind == TokenKind.Unknown || token.Token.IsMalformed,
            SyntaxNode node => node.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.SkippedTokens)
                || node.DescendantTokens().Any(t => t.IsMissing || t.Kind == TokenKind.Unknown || t.Token.IsMalformed),
            _ => true,
        };

    private void MakeFixesCheckFirst(int index)
    {
        Diagnostic old = _diagnostics[index];
        _diagnostics[index] = new Diagnostic(
            old.Code,
            old.Severity,
            old.Message,
            old.Location,
            old.Related,
            [.. old.Fixes.Select(f => new SuggestedFix(f.Title, f.Edits, false))]);
    }

    private SuggestedFix? SplitComparisonFix(SyntaxElement left, SyntaxToken op)
    {
        if (left is not SyntaxNode { Kind: SyntaxKind.BinaryExpression } previous || previous.Children.Count != 3)
        {
            return null;
        }

        SyntaxElement middle = previous.Children[2];
        if (middle.FirstToken.IsMissing || middle.LastToken.IsMissing)
        {
            return null;
        }

        string middleText = _file.Text.Substring(middle.Span.Start, middle.Span.Length);
        bool simple = ReferenceEquals(middle.FirstToken, middle.LastToken)
            && middle.FirstToken.Kind is TokenKind.Name or TokenKind.IntegerLiteral or TokenKind.FloatLiteral;
        bool ordering = IsOrdering(previous.Children[1].FirstToken.Kind) && IsOrdering(op.Kind);
        string before = op.Span.Start > 0 && _file.Text[op.Span.Start - 1] is not (' ' or '\t') ? " " : string.Empty;
        var edit = new TextEdit(new SourceLocation(_file, new TextSpan(op.Span.Start, 0)), $"{before}and {middleText} ");
        return new SuggestedFix($"Insert 'and {middleText}'", [edit], simple && ordering);
    }

    private static bool IsOrdering(TokenKind kind) =>
        kind is TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual;

    private SyntaxElement ParseNot()
    {
        var nots = new List<SyntaxToken>();
        while (Kind == TokenKind.NotKeyword)
        {
            nots.Add(Take());
        }

        return WrapInPrefixes(nots, ParseBinary(CompareLevel));
    }

    private static SyntaxElement WrapInPrefixes(List<SyntaxToken> prefixes, SyntaxElement operand)
    {
        for (int i = prefixes.Count - 1; i >= 0; i--)
        {
            operand = new SyntaxNode(SyntaxKind.UnaryExpression, [prefixes[i], operand]);
        }

        return operand;
    }

    private SyntaxElement ParseUnary()
    {
        var prefixes = new List<SyntaxToken>();
        while (Kind is TokenKind.Minus or TokenKind.Tilde or TokenKind.AwaitKeyword or TokenKind.FrozenKeyword)
        {
            prefixes.Add(Take());
        }

        int awaits = prefixes.Count(p => p.Kind == TokenKind.AwaitKeyword);
        bool negated = prefixes.Count > 0 && prefixes[^1].Kind == TokenKind.Minus;
        SyntaxElement operand = ParsePostfix(ParsePrimary(negated), stopAtTry: awaits > 0);
        for (int i = prefixes.Count - 1; i >= 0; i--)
        {
            operand = new SyntaxNode(SyntaxKind.UnaryExpression, [prefixes[i], operand]);
            if (prefixes[i].Kind == TokenKind.AwaitKeyword)
            {
                awaits--;
                operand = ParsePostfix(operand, stopAtTry: awaits > 0);
            }
        }

        return operand;
    }

    private SyntaxElement ParsePostfixOnly() => ParsePostfix(ParsePrimary(negated: false), stopAtTry: false);

    private SyntaxElement ParsePostfix(SyntaxElement target, bool stopAtTry)
    {
        while (true)
        {
            switch (Kind)
            {
                case TokenKind.Less when target is SyntaxNode { Kind: SyntaxKind.NameExpression, Children.Count: 1 } name
                    && name.FirstToken.Kind == TokenKind.TypeName && LooksLikeDataTypeApplication(name.FirstToken):
                    target = new SyntaxNode(SyntaxKind.NameExpression, [name.FirstToken, ParseDataTypeArguments()]);
                    break;
                case TokenKind.Dot:
                    target = new SyntaxNode(SyntaxKind.FieldAccessExpression, [target, Take(), ExpectName()]);
                    break;
                case TokenKind.OpenParen:
                    target = new SyntaxNode(SyntaxKind.CallExpression, [target, ParseArguments()]);
                    break;
                case TokenKind.OpenBracket:
                    SyntaxToken open = Take();
                    SyntaxElement index = ParseExpression();
                    target = new SyntaxNode(SyntaxKind.IndexExpression, [target, open, index, Expect(TokenKind.CloseBracket, open)]);
                    break;
                case TokenKind.Question when !stopAtTry:
                    target = new SyntaxNode(SyntaxKind.TryExpression, [target, Take()]);
                    break;
                default:
                    return target;
            }
        }
    }

    private SyntaxNode ParseArguments()
    {
        SyntaxToken open = Take();
        var children = new List<SyntaxElement> { open };
        ParseSeparated(children, TokenKind.CloseParen, ParseArgument, kind => IsExpressionStart(kind) || kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword);
        children.Add(Expect(TokenKind.CloseParen, open));
        return new SyntaxNode(SyntaxKind.ArgumentList, children);
    }

    private SyntaxNode ParseArgument()
    {
        var children = new List<SyntaxElement>();
        if (Kind is TokenKind.Name or TokenKind.TypeName && PeekKind(1) == TokenKind.Colon)
        {
            children.Add(Take());
            children.Add(Take());
        }

        if (Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword)
        {
            children.Add(Take());
        }

        children.Add(ParseExpression());
        return new SyntaxNode(SyntaxKind.Argument, children);
    }

    private SyntaxNode ParsePrimary(bool negated)
    {
        if (TokenFacts.IsKeyword(Kind) && PeekKind(1) == TokenKind.Dot && _reservedModules.Contains(TextOf(Current)))
        {
            return new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]);
        }

        switch (Kind)
        {
            case TokenKind.IntegerLiteral:
                SyntaxToken number = Take();
                bool postfixFollows = Kind is TokenKind.Dot or TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.Question;
                if (number.Token.IntegerValue == SmallestIntMagnitude && (!negated || postfixFollows) && !number.Token.IsMalformed)
                {
                    Report(DiagnosticCodes.WholeNumberTooBig, number.Span, SmallestIntMessage(number, negated));
                }

                return new SyntaxNode(SyntaxKind.LiteralExpression, [number]);
            case TokenKind.FloatLiteral:
            case TokenKind.TextLiteral:
            case TokenKind.TrueKeyword:
            case TokenKind.FalseKeyword:
                return new SyntaxNode(SyntaxKind.LiteralExpression, [Take()]);
            case TokenKind.TextStart:
                return ParseText();
            case TokenKind.CheckedTextLiteral:
                return new SyntaxNode(SyntaxKind.CheckedTextExpression, [Take()]);
            case TokenKind.ResultKeyword or TokenKind.ValueKeyword when _reservedDeclared.Contains(TextOf(Current)):
                return new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]);
            case TokenKind.Name when StartsLibraryBlock():
                return ParseLibraryBlock();
            case TokenKind.Name when StartsObsoleteBlock():
                return ParseObsoleteBlock();
            case TokenKind.Name:
            case TokenKind.TypeName:
            case TokenKind.ResultKeyword:
            case TokenKind.ValueKeyword:
                return new SyntaxNode(SyntaxKind.NameExpression, [Take()]);
            case TokenKind.OpenParen:
                SyntaxToken open = Take();
                SyntaxElement inner = ParseExpression();
                return new SyntaxNode(SyntaxKind.ParenthesizedExpression, [open, inner, Expect(TokenKind.CloseParen, open)]);
            case TokenKind.OpenBracket:
                return ParseListOrMap();
            case TokenKind.IfKeyword:
                return ParseIf();
            case TokenKind.OldKeyword:
                return ParseOld();
            case TokenKind.MatchKeyword:
                return ParseMatch();
            case TokenKind.FnKeyword when PeekKind(1) == TokenKind.OpenParen:
                return ParseFunctionExpression();
            case TokenKind.WithKeyword:
                return ParseWith(SyntaxKind.WithExpression);
            case TokenKind.ParallelKeyword:
                return ParseParallel();
            case TokenKind.ForallKeyword:
            case TokenKind.ExistsKeyword:
                return ParseQuantifier();
            case TokenKind.Underscore:
                SyntaxToken underscore = Take();
                Report(
                    DiagnosticCodes.ExpectedExpression,
                    underscore.Span,
                    "'_' is not a value and cannot be read; it only ignores a result on purpose, as in 'let _ = save(file)'.");
                return new SyntaxNode(SyntaxKind.SkippedTokens, [underscore]);
            case TokenKind.Unknown:
                var unknown = new List<SyntaxElement>();
                while (Kind == TokenKind.Unknown)
                {
                    unknown.Add(Take());
                }

                if (IsExpressionStart(Kind))
                {
                    unknown.Add(ParseExpression());
                }
                else
                {
                    unknown.Add(SyntaxToken.Missing(TokenKind.Name, MissingPosition()));
                }
                return new SyntaxNode(SyntaxKind.SkippedTokens, unknown);
            default:
                int position = MissingPosition();
                Report(DiagnosticCodes.ExpectedExpression, new TextSpan(position, 0), $"A value is missing here; found {DescribeCurrent()}.");
                return new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, position)]);
        }
    }

    private string SmallestIntMessage(SyntaxToken number, bool negated)
    {
        const string TooBig = "This whole number does not fit in 64 bits; the largest Int is 9223372036854775807.";
        string text = TextOf(number.Token);
        if (text.Length > 1 && text[0] == '0' && text[1] is 'x' or 'X' or 'b' or 'B')
        {
            return TooBig;
        }

        return negated
            ? TooBig + " -9223372036854775808 is allowed only on its own; to use it with '.', '(', '[' or '?', put it in brackets: (-9223372036854775808)."
            : TooBig + " Only -9223372036854775808 may be written with this many digits.";
    }

    private SyntaxNode ParseText()
    {
        if (Kind == TokenKind.TextLiteral)
        {
            return new SyntaxNode(SyntaxKind.LiteralExpression, [Take()]);
        }

        var children = new List<SyntaxElement> { Take() };
        while (true)
        {
            int openBrace = _lastRealEnd - 1;
            children.Add(new SyntaxNode(SyntaxKind.TextHole, [ParseExpression()]));
            if (Kind is not (TokenKind.TextMiddle or TokenKind.TextEnd or TokenKind.NewLine or TokenKind.EndOfFile))
            {
                int firstIndex = _position;
                var skipped = new List<SyntaxElement>();
                while (Kind is not (TokenKind.TextMiddle or TokenKind.TextEnd or TokenKind.NewLine or TokenKind.EndOfFile))
                {
                    skipped.Add(Take());
                }

                int? closeBrace = Kind is TokenKind.TextMiddle or TokenKind.TextEnd ? Current.Span.Start : null;
                children.Add(SkipExtraInsertedValue(skipped, firstIndex, openBrace, closeBrace));
            }

            if (Kind == TokenKind.TextMiddle)
            {
                children.Add(Take());
                continue;
            }

            children.Add(Expect(TokenKind.TextEnd));
            return new SyntaxNode(SyntaxKind.TextExpression, children);
        }
    }

    private SyntaxNode SkipExtraInsertedValue(List<SyntaxElement> skipped, int firstIndex, int openBrace, int? closeBrace)
    {
        Token first = skipped[0].FirstToken.Token;
        if (first.Kind != TokenKind.Unknown && !first.IsMalformed && firstIndex != _lastErrorTokenIndex && _statementBroken)
        {
            _lastErrorTokenIndex = _position;
        }
        else if (first.Kind != TokenKind.Unknown && !first.IsMalformed && firstIndex != _lastErrorTokenIndex)
        {
            _statementBroken = true;
            var span = TextSpan.FromBounds(skipped[0].Span.Start, Math.Max(skipped[0].Span.Start, skipped[^1].Span.End));
            int from = span.Start;
            while (from > 0 && _file.Text[from - 1] is ' ' or '\t')
            {
                from--;
            }

            var fixes = new List<SuggestedFix>
            {
                new($"Delete '{_file.Text[from..span.End]}'", [new TextEdit(new SourceLocation(_file, TextSpan.FromBounds(from, span.End)), string.Empty)], false),
            };
            if (closeBrace is int close && openBrace >= 0 && _file.Text[openBrace] == '{' && _file.Text[close] == '}')
            {
                fixes.Add(new SuggestedFix(
                    "Write \\{ and \\} to show braces",
                    [
                        new TextEdit(new SourceLocation(_file, new TextSpan(openBrace, 0)), "\\"),
                        new TextEdit(new SourceLocation(_file, new TextSpan(close, 0)), "\\"),
                    ],
                    false));
            }

            _lastErrorTokenIndex = _position;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnexpectedToken.Code,
                Severity.Error,
                "Only one value may be inserted between '{' and '}' in a text. To show the braces themselves, write \\{ and \\}.",
                new SourceLocation(_file, span),
                null,
                fixes));
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private SyntaxNode ParseListOrMap()
    {
        SyntaxToken open = Take();
        var children = new List<SyntaxElement> { open };
        if (Kind == TokenKind.Colon && PeekKind(1) == TokenKind.CloseBracket)
        {
            children.Add(Take());
            children.Add(Take());
            return new SyntaxNode(SyntaxKind.MapExpression, children);
        }

        if (Kind == TokenKind.CloseBracket)
        {
            children.Add(Take());
            return new SyntaxNode(SyntaxKind.ListExpression, children);
        }

        SyntaxElement first = ParseExpression();
        if (Kind == TokenKind.Colon)
        {
            children.Add(new SyntaxNode(SyntaxKind.MapEntry, [first, Take(), ParseExpression()]));
            ParseSeparatedTail(children, TokenKind.CloseBracket, ParseMapEntry, IsExpressionStart);
            children.Add(Expect(TokenKind.CloseBracket, open));
            return new SyntaxNode(SyntaxKind.MapExpression, children);
        }

        children.Add(first);
        ParseSeparatedTail(children, TokenKind.CloseBracket, ParseExpression, IsExpressionStart);
        children.Add(Expect(TokenKind.CloseBracket, open));
        return new SyntaxNode(SyntaxKind.ListExpression, children);
    }

    private SyntaxNode ParseMapEntry()
    {
        SyntaxElement key = ParseExpression();
        return new SyntaxNode(SyntaxKind.MapEntry, [key, Expect(TokenKind.Colon), ParseExpression()]);
    }

    private SyntaxNode ParseIf()
    {
        SyntaxToken ifKeyword = Take();
        SyntaxElement condition = ParseCondition();
        if (Kind == TokenKind.Name && !NextTokenOnNewLine() && string.Equals(TextOf(Current), "then", StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.UnexpectedToken,
                Current.Span,
                "Agni writes an 'if' branch in '{ }', without 'then', as in 'if cond { a } else { b }'.");
        }

        SyntaxNode thenBlock = ParseBlock(endsAtElse: true);
        var children = new List<SyntaxElement> { ifKeyword, condition, thenBlock };
        if (thenBlock.FirstToken.IsMissing && thenBlock.LastToken.IsMissing && TakeSameLineRemainder() is { } rest)
        {
            children.Add(rest);
            return new SyntaxNode(SyntaxKind.IfExpression, children);
        }

        bool bracelessBranch = thenBlock.FirstToken.IsMissing;
        while (Kind == TokenKind.ElseKeyword)
        {
            SyntaxToken elseKeyword = Take();
            if (Kind == TokenKind.IfKeyword)
            {
                SyntaxToken elseIfKeyword = Take();
                SyntaxElement elseIfCondition = ParseCondition();
                SyntaxNode elseIfBlock = bracelessBranch && Kind == TokenKind.NewLine
                    ? OwnStatement(() => ParseBlock(endsAtElse: true))
                    : ParseBlock(endsAtElse: true);
                bracelessBranch = elseIfBlock.FirstToken.IsMissing;
                var elseIfChildren = new List<SyntaxElement> { elseKeyword, elseIfKeyword, elseIfCondition, elseIfBlock };
                if (elseIfBlock.FirstToken.IsMissing && elseIfBlock.LastToken.IsMissing && TakeSameLineRemainder() is { } elseIfRest)
                {
                    elseIfChildren.Add(elseIfRest);
                    children.Add(new SyntaxNode(SyntaxKind.ElseIfClause, elseIfChildren));
                    break;
                }

                children.Add(new SyntaxNode(SyntaxKind.ElseIfClause, elseIfChildren));
                continue;
            }

            SyntaxNode elseBlock = ParseBlock();
            var elseChildren = new List<SyntaxElement> { elseKeyword, elseBlock };
            if (elseBlock.FirstToken.IsMissing && TakeSameLineRemainder() is { } elseRest)
            {
                elseChildren.Add(elseRest);
            }

            children.Add(new SyntaxNode(SyntaxKind.ElseClause, elseChildren));
            break;
        }

        return new SyntaxNode(SyntaxKind.IfExpression, children);
    }

    private SyntaxNode ParseOld()
    {
        SyntaxToken keyword = Take();
        SyntaxToken open = Expect(TokenKind.OpenParen);
        if (open.IsMissing)
        {
            return new SyntaxNode(SyntaxKind.OldExpression, [keyword, open]);
        }

        SyntaxElement inner = ParseExpression();
        return new SyntaxNode(SyntaxKind.OldExpression, [keyword, open, inner, Expect(TokenKind.CloseParen, open)]);
    }

    private SyntaxNode ParseQuantifier()
    {
        SyntaxToken keyword = Take();
        return new SyntaxNode(
            SyntaxKind.QuantifierExpression,
            [keyword, ExpectName(), Expect(TokenKind.InKeyword), ParseExpression(), Expect(TokenKind.Colon), ParseExpression()]);
    }
}
