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
        TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.TextLiteral or TokenKind.TextStart
        or TokenKind.Name or TokenKind.TypeName
        or TokenKind.TrueKeyword or TokenKind.FalseKeyword or TokenKind.ResultKeyword or TokenKind.ValueKeyword or TokenKind.OldKeyword
        or TokenKind.OpenParen or TokenKind.OpenBracket
        or TokenKind.Minus or TokenKind.Tilde or TokenKind.NotKeyword or TokenKind.AwaitKeyword or TokenKind.FrozenKeyword
        or TokenKind.IfKeyword or TokenKind.MatchKeyword or TokenKind.ForallKeyword or TokenKind.ExistsKeyword
        or TokenKind.ParallelKeyword;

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
        while (LevelOf(Kind) == level)
        {
            SyntaxToken op = Take();
            if (chained && level is CompareLevel or RangeLevel)
            {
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

            children.Add(ParseBinary(level + 1));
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
        var edit = new TextEdit(new SourceLocation(_file, new TextSpan(op.Span.Start, 0)), $"and {middleText} ");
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

        SyntaxElement operand = ParseBinary(CompareLevel);
        for (int i = nots.Count - 1; i >= 0; i--)
        {
            operand = new SyntaxNode(SyntaxKind.UnaryExpression, [nots[i], operand]);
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
        switch (Kind)
        {
            case TokenKind.IntegerLiteral:
                SyntaxToken number = Take();
                if (number.Token.IntegerValue == SmallestIntMagnitude && !negated && !number.Token.IsMalformed)
                {
                    Report(
                        DiagnosticCodes.WholeNumberTooBig,
                        number.Span,
                        "This whole number does not fit in 64 bits; the largest Int is 9223372036854775807. Only -9223372036854775808 may be written with this many digits.");
                }

                return new SyntaxNode(SyntaxKind.LiteralExpression, [number]);
            case TokenKind.FloatLiteral:
            case TokenKind.TextLiteral:
            case TokenKind.TrueKeyword:
            case TokenKind.FalseKeyword:
                return new SyntaxNode(SyntaxKind.LiteralExpression, [Take()]);
            case TokenKind.TextStart:
                return ParseText();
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
                return ParseNotYetSupportedGroup("'old(...)' is", TokenKind.CloseParen);
            case TokenKind.MatchKeyword:
                return ParseNotYetSupportedGroup("'match' is", TokenKind.CloseBrace);
            case TokenKind.ParallelKeyword:
                return ParseNotYetSupportedGroup("'parallel' blocks are", TokenKind.CloseBrace);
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

                unknown.Add(SyntaxToken.Missing(TokenKind.Name, MissingPosition()));
                return new SyntaxNode(SyntaxKind.SkippedTokens, unknown);
            default:
                int position = MissingPosition();
                Report(DiagnosticCodes.ExpectedExpression, new TextSpan(position, 0), $"A value is missing here; found {DescribeCurrent()}.");
                return new SyntaxNode(SyntaxKind.NameExpression, [SyntaxToken.Missing(TokenKind.Name, position)]);
        }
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
            children.Add(new SyntaxNode(SyntaxKind.TextHole, [ParseExpression()]));
            if (Kind is not (TokenKind.TextMiddle or TokenKind.TextEnd or TokenKind.NewLine or TokenKind.EndOfFile))
            {
                int firstIndex = _position;
                var skipped = new List<SyntaxElement>();
                while (Kind is not (TokenKind.TextMiddle or TokenKind.TextEnd or TokenKind.NewLine or TokenKind.EndOfFile))
                {
                    skipped.Add(Take());
                }

                children.Add(Skip(skipped, DiagnosticCodes.UnexpectedToken, "Only one value may be inserted between '{' and '}' in a text.", firstIndex)!);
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
        var children = new List<SyntaxElement> { Take(), ParseExpression(), ParseBlock() };
        while (Kind == TokenKind.ElseKeyword)
        {
            SyntaxToken elseKeyword = Take();
            if (Kind == TokenKind.IfKeyword)
            {
                children.Add(new SyntaxNode(SyntaxKind.ElseIfClause, [elseKeyword, Take(), ParseExpression(), ParseBlock()]));
                continue;
            }

            children.Add(new SyntaxNode(SyntaxKind.ElseClause, [elseKeyword, ParseBlock()]));
            break;
        }

        return new SyntaxNode(SyntaxKind.IfExpression, children);
    }

    private SyntaxNode ParseNotYetSupportedGroup(string what, TokenKind closing)
    {
        SyntaxToken keyword = Take();
        ReportNotYetSupported(keyword, what);
        var children = new List<SyntaxElement> { keyword };
        children.AddRange(TakeBalanced(stopAtComma: true, stopAfterClosing: closing));
        return new SyntaxNode(SyntaxKind.NotYetSupported, children);
    }

    private SyntaxNode ParseQuantifier()
    {
        SyntaxToken keyword = Take();
        ReportNotYetSupported(keyword, "Quantifiers ('forall', 'exists') are");
        return new SyntaxNode(
            SyntaxKind.NotYetSupported,
            [keyword, ExpectName(), Expect(TokenKind.InKeyword), ParseExpression(), Expect(TokenKind.Colon), ParseExpression()]);
    }
}
