using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseFile()
    {
        var children = new List<SyntaxElement>();
        bool seenItem = false;
        if (Kind == TokenKind.RefinesKeyword)
        {
            children.Add(ParseNotYetSupportedLine("A 'refines' line is"));
        }

        while (Kind != TokenKind.EndOfFile)
        {
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
            }
            else if (Kind == TokenKind.UseKeyword)
            {
                bool before = !seenItem;
                OwnStatement(() =>
                {
                    children.Add(ParseUseLine(!before));
                    if (before)
                    {
                        _useInsertAt = AfterLine(_lastRealEnd);
                    }

                    ReportSecondDeclarationOnLine();
                });
            }
            else if (IsItemStart())
            {
                OwnStatement(() => AtStatementStart(() =>
                {
                    children.Add(ParseItem());
                    ReportSecondDeclarationOnLine();
                    return true;
                }));
                seenItem = true;
            }
            else
            {
                children.Add(OwnStatement(() => SkipRestOfLine(
                    DiagnosticCodes.ExpectedItem,
                    $"Expected a declaration such as 'fn' or 'test' here; found {DescribeCurrent()}.")));
            }
        }

        children.Add(new SyntaxToken(Current));
        return new SyntaxNode(SyntaxKind.File, children);
    }

    private void ReportSecondDeclarationOnLine()
    {
        if (Kind is TokenKind.NewLine or TokenKind.EndOfFile || !IsItemStart())
        {
            return;
        }

        var between = TextSpan.FromBounds(Math.Min(_lastRealEnd, Current.Span.Start), Current.Span.Start);
        if (_file.Text.AsSpan(between.Start, between.Length).IndexOfAny('\n', '\r') >= 0)
        {
            return;
        }

        Report(
            DiagnosticCodes.OneDeclarationPerLine,
            Current.Span,
            $"{DescribeCurrent()} starts a second declaration on the same line; each declaration starts on a line of its own.",
            fix: new SuggestedFix("Start it on a new line", [new TextEdit(new SourceLocation(_file, between), "\n")], isMachineSafe: true));
    }

    private bool IsItemStart() => Kind switch
    {
        TokenKind.FnKeyword => PeekKind(1) != TokenKind.OpenParen,
        TokenKind.PubKeyword or TokenKind.TestKeyword or TokenKind.AsyncKeyword
            or TokenKind.RecordKeyword or TokenKind.ChoiceKeyword or TokenKind.InterfaceKeyword or TokenKind.TypeKeyword
            or TokenKind.KeeperKeyword or TokenKind.ForeignKeyword or TokenKind.LemmaKeyword
            or TokenKind.UseKeyword or TokenKind.RefinesKeyword => true,
        TokenKind.MutKeyword => PeekKind(1) == TokenKind.FnKeyword,
        _ => false,
    };

    private int AfterLine(int offset)
    {
        int newLine = _file.Text.IndexOf('\n', offset);
        return newLine < 0 ? _file.Text.Length : newLine + 1;
    }

    private SuggestedFix? MoveUseLineFix(SyntaxToken use)
    {
        bool simpleLine = Kind == TokenKind.Name
            && (PeekKind(1) is TokenKind.NewLine or TokenKind.EndOfFile
                || (TextOf(Current) == "package" && PeekKind(1) is TokenKind.TextLiteral && PeekKind(2) is TokenKind.NewLine or TokenKind.EndOfFile));
        string text = _file.Text;
        int lineStart = use.Span.Start;
        while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
        {
            lineStart--;
        }

        if (!simpleLine || (lineStart > 0 && text[lineStart - 1] != '\n'))
        {
            return null;
        }

        int contentEnd = text.IndexOf('\n', use.Span.Start);
        contentEnd = contentEnd < 0 ? text.Length : contentEnd;
        int textEnd = contentEnd;
        while (textEnd > use.Span.Start && text[textEnd - 1] is ' ' or '\t' or '\r')
        {
            textEnd--;
        }

        string line = text[use.Span.Start..textEnd];
        TextSpan removed = contentEnd < text.Length
            ? TextSpan.FromBounds(lineStart, contentEnd + 1)
            : TextSpan.FromBounds(lineStart > 0 ? lineStart - 1 : 0, text.Length);
        var edits = new List<TextEdit>
        {
            new(new SourceLocation(_file, new TextSpan(_useInsertAt, 0)), line + "\n"),
            new(new SourceLocation(_file, removed), string.Empty),
        };
        bool first = !_movedUseLine;
        _movedUseLine = true;
        return new SuggestedFix("Move the 'use' line to the top of the file", edits, first);
    }

    private SyntaxNode ParseUseLine(bool seenItem)
    {
        SyntaxToken use = Take();
        if (seenItem)
        {
            Report(
                DiagnosticCodes.UseLineAfterDeclaration,
                use.Span,
                "'use' lines come before the first declaration of a file.",
                fix: MoveUseLineFix(use));
        }

        var children = new List<SyntaxElement> { use };
        if (Kind == TokenKind.Name && TextOf(Current) == "package" && PeekKind(1) is TokenKind.TextLiteral or TokenKind.TextStart)
        {
            children.Add(Take());
            children.Add(ParseText());
        }
        else
        {
            children.Add(ExpectName());
        }

        return new SyntaxNode(SyntaxKind.UseLine, children);
    }

    private SyntaxNode ParseItem()
    {
        SyntaxToken? pub = TakeIf(TokenKind.PubKeyword);
        switch (Kind)
        {
            case TokenKind.FnKeyword:
            case TokenKind.AsyncKeyword:
            case TokenKind.MutKeyword when PeekKind(1) == TokenKind.FnKeyword:
                return ParseFunction(pub);
            case TokenKind.TestKeyword:
                return ParseTest(pub);
            case TokenKind.RecordKeyword:
                return ParseRecord(pub);
            case TokenKind.ChoiceKeyword:
                return ParseChoice(pub);
            case TokenKind.InterfaceKeyword:
                return ParseNotYetSupportedLine("Interfaces are", pub);
            case TokenKind.TypeKeyword:
                return ParseRangeType(pub);
            case TokenKind.KeeperKeyword:
                return ParseNotYetSupportedLine("Keepers are", pub);
            case TokenKind.ForeignKeyword:
                return ParseForeign(pub);
            case TokenKind.LemmaKeyword:
                return ParseNotYetSupportedLine("Lemmas are", pub);
            case TokenKind.RefinesKeyword:
                return ParseNotYetSupportedLine("A 'refines' line is", pub);
            case TokenKind.UseKeyword when pub is null:
                return ParseUseLine(seenItem: true);
            default:
                var children = new List<SyntaxElement>();
                if (pub is not null)
                {
                    children.Add(pub);
                }

                children.Add(Missing(TokenKind.FnKeyword, null));
                return new SyntaxNode(SyntaxKind.SkippedTokens, children);
        }
    }

    private SyntaxNode ParseNotYetSupportedLine(string what, SyntaxToken? pub = null)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        SyntaxToken keyword = Take();
        children.Add(keyword);
        ReportNotYetSupported(keyword, what);
        children.AddRange(TakeBalanced());
        return new SyntaxNode(SyntaxKind.NotYetSupported, children);
    }

    private SyntaxNode ParseFunction(SyntaxToken? pub)
    {
        _reservedDeclared.Clear();
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        if (Kind == TokenKind.AsyncKeyword)
        {
            children.Add(Take());
        }

        if (Kind == TokenKind.MutKeyword)
        {
            children.Add(Take());
        }

        children.Add(Expect(TokenKind.FnKeyword));
        if (Kind is not (TokenKind.Name or TokenKind.TypeName or TokenKind.NewLine) && NameBeforeOpenParenLaterOnLine())
        {
            children.Add(SkipUntil(
                kind => kind is TokenKind.Name or TokenKind.TypeName && PeekKind(1) == TokenKind.OpenParen,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} in the function header; the function's name comes right after 'fn'."));
        }

        children.Add(ExpectName());
        if (Kind == TokenKind.Less)
        {
            children.Add(ParseGenericParameters());
        }

        if (Kind != TokenKind.OpenParen && Kind != TokenKind.NewLine && KindLaterOnLine(kind => kind == TokenKind.OpenParen))
        {
            children.Add(SkipUntil(
                kind => kind == TokenKind.OpenParen,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} in the function header; the parameters in brackets come right after the function's name."));
        }

        children.Add(ParseParameters());
        if (ParseReturnType() is { } returnType)
        {
            children.Add(returnType);
        }

        while (Kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(Kind == TokenKind.DecreasesKeyword
                ? ParsePromise("'decreases' on a function is")
                : ParseFunctionPromise());
        }

        if (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace)
        {
            children.Add(Take());
        }

        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.FunctionDeclaration, children);
    }

    private SyntaxNode ParseFunctionPromise() =>
        OwnStatement(() => new SyntaxNode(SyntaxKind.Promise, [Take(), ParseExpression()]));

    private SyntaxNode ParsePromise(string what) =>
        OwnStatement(() =>
        {
            SyntaxToken keyword = Take();
            ReportNotYetSupported(keyword, what);
            return new SyntaxNode(SyntaxKind.NotYetSupported, [keyword, ParseExpression()]);
        });

    private SyntaxNode ParseBindingPromise() =>
        OwnStatement(() =>
        {
            SyntaxToken keyword = Take();
            if (!_statementBroken)
            {
                Report(
                    DiagnosticCodes.PromiseOnBinding,
                    keyword.Span,
                    $"A binding to .NET cannot carry '{TextOf(keyword.Token)}': Agni trusts no promise across the boundary to .NET. Put the promise on an Agni function that calls the binding.");
            }

            return new SyntaxNode(SyntaxKind.NotYetSupported, [keyword, ParseExpression()]);
        });

    private SyntaxNode ParseGenericParameters()
    {
        SyntaxToken open = Take();
        var children = new List<SyntaxElement> { open };
        ParseSeparated(children, TokenKind.Greater, ParseGenericParameter, kind => kind is TokenKind.TypeName or TokenKind.Name);
        children.Add(Expect(TokenKind.Greater, open));
        return new SyntaxNode(SyntaxKind.GenericParameterList, children);
    }

    private SyntaxNode ParseGenericParameter()
    {
        var children = new List<SyntaxElement> { ExpectName() };
        if (Kind == TokenKind.Colon)
        {
            children.Add(Take());
            children.Add(ParseType());
        }

        return new SyntaxNode(SyntaxKind.GenericParameter, children);
    }

    private SyntaxNode? ParseReturnType()
    {
        bool arrowWasInside = _arrowSkippedInParameters;
        _arrowSkippedInParameters = false;
        if (Kind == TokenKind.Arrow)
        {
            return new SyntaxNode(SyntaxKind.ReturnType, [Take(), ParseType()]);
        }

        if (arrowWasInside && Kind is TokenKind.TypeName or TokenKind.Name && !NextTokenOnNewLine())
        {
            return new SyntaxNode(SyntaxKind.ReturnType, [SyntaxToken.Missing(TokenKind.Arrow, MissingPosition()), ParseType()]);
        }

        return null;
    }

    private SyntaxNode ParseParameters()
    {
        _arrowSkippedInParameters = false;
        SyntaxToken open = Expect(TokenKind.OpenParen);
        var children = new List<SyntaxElement> { open };
        if (!open.IsMissing || (StartsParameter(Kind) && ClosesLaterOnLine(TokenKind.CloseParen)))
        {
            ParseSeparated(children, TokenKind.CloseParen, ParseParameter, StartsParameter);
        }

        children.Add(Expect(TokenKind.CloseParen, open));
        return new SyntaxNode(SyntaxKind.ParameterList, children);
    }

    private bool StartsParameter(TokenKind kind) =>
        kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword
        || (kind == TokenKind.Name && Kind == kind && PeekKind(1) == TokenKind.Colon);

    private SyntaxNode ParseParameter()
    {
        var children = new List<SyntaxElement>();
        if (Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword)
        {
            children.Add(Take());
        }

        if (Kind == TokenKind.Underscore && PeekKind(1) == TokenKind.Colon)
        {
            int position = MissingPosition();
            SyntaxToken underscore = Take();
            Report(
                DiagnosticCodes.MissingToken,
                new TextSpan(position, 0),
                "'_' cannot name a parameter. A parameter that is never used should be removed; otherwise give it a name that says what it holds.");
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [underscore]));
            children.Add(SyntaxToken.Missing(TokenKind.Name, underscore.Span.End));
        }
        else if (Kind is TokenKind.VarKeyword or TokenKind.LetKeyword && PeekKind(1) is TokenKind.Name && PeekKind(2) == TokenKind.Colon)
        {
            SyntaxToken word = Take();
            string text = TextOf(word.Token);
            int end = Current.Span.Start;
            Report(
                DiagnosticCodes.UnexpectedToken,
                word.Span,
                $"A parameter is written 'name: Type', without '{text}'; a parameter cannot be changed inside its function.",
                fix: new SuggestedFix($"Remove '{text}'", [new TextEdit(new SourceLocation(_file, TextSpan.FromBounds(word.Span.Start, end)), string.Empty)], false));
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [word]));
            children.Add(Take());
        }
        else if (Kind is TokenKind.Name or TokenKind.TypeName && PeekKind(1) is TokenKind.Name or TokenKind.TypeName && PeekKind(2) == TokenKind.Colon)
        {
            int firstIndex = _position;
            string stray = DescribeCurrent();
            children.Add(Skip([Take()], DiagnosticCodes.UnexpectedToken, $"Unexpected {stray} before a parameter; a parameter is written 'name: Type'.", firstIndex)!);
            children.Add(Take());
        }
        else if (Kind == TokenKind.TypeName && PeekKind(1) == TokenKind.Name && PeekKind(2) is TokenKind.Comma or TokenKind.CloseParen)
        {
            SyntaxToken typeName = Take();
            SyntaxToken name = Take();
            string typeText = TextOf(typeName.Token);
            string nameText = TextOf(name.Token);
            Report(
                DiagnosticCodes.MissingToken,
                TextSpan.FromBounds(typeName.Span.Start, name.Span.End),
                $"A parameter is written name first, then its type, as in '{nameText}: {typeText}'.",
                fix: new SuggestedFix(
                    $"Write '{nameText}: {typeText}'",
                    [new TextEdit(new SourceLocation(_file, TextSpan.FromBounds(typeName.Span.Start, name.Span.End)), $"{nameText}: {typeText}")],
                    false));
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [typeName]));
            children.Add(name);
            children.Add(SyntaxToken.Missing(TokenKind.Colon, name.Span.End));
            children.Add(new SyntaxNode(SyntaxKind.TypeReference, [SyntaxToken.Missing(TokenKind.TypeName, name.Span.End)]));
            return new SyntaxNode(SyntaxKind.Parameter, children);
        }
        else if (!TryTakeReservedWordAsName(children, "a parameter", TokenKind.Colon))
        {
            children.Add(ExpectName());
        }

        children.Add(Expect(TokenKind.Colon));
        children.Add(ParseType());
        return new SyntaxNode(SyntaxKind.Parameter, children);
    }

    private SyntaxNode ParseTest(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
            var removal = new TextSpan(pub.Span.Start, Current.Span.Start - pub.Span.Start);
            Report(
                DiagnosticCodes.PubNotAllowed,
                pub.Span,
                "'pub' does not apply to a test; tests are never used from other files.",
                fix: new SuggestedFix("Remove 'pub'", [new TextEdit(new SourceLocation(_file, removal), string.Empty)], isMachineSafe: true));
        }

        children.Add(Take());
        if (Kind is TokenKind.TextLiteral or TokenKind.TextStart)
        {
            children.Add(ParseText());
        }
        else
        {
            children.Add(Missing(TokenKind.TextLiteral, null));
        }

        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.TestDeclaration, children);
    }

    private SyntaxNode ParseType()
    {
        var children = new List<SyntaxElement>();
        if (Kind == TokenKind.FnKeyword && PeekKind(1) == TokenKind.OpenParen)
        {
            return ParseFunctionType();
        }

        if (Kind is TokenKind.TypeName or TokenKind.Name)
        {
            children.Add(Take());
        }
        else
        {
            int position = MissingPosition();
            Report(DiagnosticCodes.ExpectedType, new TextSpan(position, 0), $"A type is missing here; found {DescribeCurrent()}.");
            children.Add(SyntaxToken.Missing(TokenKind.TypeName, position));
            if (Kind == TokenKind.OpenParen)
            {
                children.AddRange(TakeBalanced(stopAfterClosing: TokenKind.CloseParen));
                if (Kind == TokenKind.Question)
                {
                    children.Add(Take());
                }
            }

            return new SyntaxNode(SyntaxKind.TypeReference, children);
        }

        if (Kind == TokenKind.Less)
        {
            if (!EnterNesting())
            {
                children.Add(SkipTooDeep());
                LeaveNesting();
                return new SyntaxNode(SyntaxKind.TypeReference, children);
            }

            SyntaxToken open = Take();
            var arguments = new List<SyntaxElement> { open };
            ParseSeparated(arguments, TokenKind.Greater, ParseType, kind => kind is TokenKind.TypeName or TokenKind.Name);
            arguments.Add(Expect(TokenKind.Greater, open));
            children.Add(new SyntaxNode(SyntaxKind.TypeArgumentList, arguments));
            LeaveNesting();
        }

        if (Kind == TokenKind.Question)
        {
            SyntaxToken question = Take();
            children.Add(question);
            if (Kind == TokenKind.Question)
            {
                var extra = new List<SyntaxElement>();
                while (Kind == TokenKind.Question)
                {
                    extra.Add(Take());
                }

                Report(
                    DiagnosticCodes.AbsentTwice,
                    TextSpan.FromBounds(question.Span.Start, ((SyntaxToken)extra[^1]).Span.End),
                    "A value that may be absent cannot itself be absent a second time, so a type cannot end in '??'. Write one '?', or, when a missing value needs a reason, write a choice whose cases say why it is missing.");
                children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, extra));
            }
        }

        return new SyntaxNode(SyntaxKind.TypeReference, children);
    }

    private void ParseSeparated(
        List<SyntaxElement> into,
        TokenKind close,
        Func<SyntaxElement> parseElement,
        Func<TokenKind, bool> canStartElement)
    {
        if (AtClose(close) || (NextTokenOnNewLine() && !canStartElement(Kind)))
        {
            return;
        }

        into.Add(parseElement());
        ParseSeparatedTail(into, close, parseElement, canStartElement);
    }

    private void ParseSeparatedTail(
        List<SyntaxElement> into,
        TokenKind close,
        Func<SyntaxElement> parseElement,
        Func<TokenKind, bool> canStartElement)
    {
        while (true)
        {
            if (Kind == TokenKind.Comma)
            {
                into.Add(Take());
                if (AtClose(close))
                {
                    return;
                }

                into.Add(parseElement());
                continue;
            }

            if (Kind == TokenKind.OpenBrace && close == TokenKind.CloseParen && BraceIsStrayInParentheses())
            {
                int strayIndex = _position;
                into.Add(Skip([Take()], DiagnosticCodes.UnexpectedToken, "Unexpected '{' in this list.", strayIndex)!);
                continue;
            }

            if (AtClose(close)
                || Kind is TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.OpenBrace or TokenKind.CloseBrace)
            {
                return;
            }

            if (IsStatementKeyword(Kind) || (IsItemStart() && Kind != TokenKind.MutKeyword))
            {
                return;
            }

            if (StartsNewStatementLine() || (NextTokenOnNewLine() && !canStartElement(Kind)) || (Kind == TokenKind.Arrow && close == TokenKind.CloseParen && !ClosesLaterOnLine(close)))
            {
                return;
            }

            if (canStartElement(Kind))
            {
                into.Add(Missing(TokenKind.Comma, null));
                into.Add(parseElement());
                continue;
            }

            int firstIndex = _position;
            _arrowSkippedInParameters = Kind == TokenKind.Arrow && close == TokenKind.CloseParen;
            List<SyntaxElement> skipped = TakeStrayInList(close, canStartElement);
            SyntaxNode? node = Skip(skipped, DiagnosticCodes.UnexpectedToken, $"Unexpected {DescribeCurrentOf(skipped)} in this list.", firstIndex);
            if (node is null)
            {
                return;
            }

            into.Add(node);
        }
    }

    private bool NameBeforeOpenParenLaterOnLine()
    {
        if (NextTokenOnNewLine())
        {
            return false;
        }

        for (int i = _position; ; i++)
        {
            Token token = TokenAt(i);
            Token next = TokenAt(i + 1);
            if (token.Kind is TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.OpenBrace or TokenKind.OpenParen
                || next.Kind is TokenKind.EndOfFile
                || LineBreakBetween(token.Span.End, next.Span.Start))
            {
                return false;
            }

            if (token.Kind is TokenKind.Name or TokenKind.TypeName && next.Kind == TokenKind.OpenParen)
            {
                return true;
            }
        }
    }

    private List<SyntaxElement> TakeStrayInList(TokenKind close, Func<TokenKind, bool> canStartElement)
    {
        var taken = new List<SyntaxElement>();
        while (Kind is not (TokenKind.Comma or TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.OpenBrace)
            && !IsClosing(Kind)
            && !AtClose(close)
            && (taken.Count == 0 || (!canStartElement(Kind) && !(Kind == TokenKind.Arrow && close == TokenKind.CloseParen))))
        {
            if (IsOpening(Kind))
            {
                taken.AddRange(TakeBalanced(stopAfterClosing: Kind == TokenKind.OpenParen ? TokenKind.CloseParen : TokenKind.CloseBracket));
                continue;
            }

            taken.Add(Take());
        }

        return taken;
    }

    private bool BraceIsStrayInParentheses()
    {
        int depth = 0;
        for (int i = _position + 1; ; i++)
        {
            TokenKind kind = TokenAt(i).Kind;
            if (kind is TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.OpenBrace or TokenKind.CloseBrace)
            {
                return false;
            }

            if (depth == 0 && kind == TokenKind.CloseParen)
            {
                return true;
            }

            if (IsOpening(kind))
            {
                depth++;
            }
            else if (IsClosing(kind) && --depth < 0)
            {
                return false;
            }
        }
    }

    private bool ClosesLaterOnLine(TokenKind close)
    {
        int depth = 0;
        for (int i = _position; ; i++)
        {
            TokenKind kind = TokenAt(i).Kind;
            if (kind is TokenKind.NewLine or TokenKind.EndOfFile || (depth == 0 && kind == TokenKind.OpenBrace))
            {
                return false;
            }

            if (i > _position && depth == 0 && kind == close)
            {
                return true;
            }

            if (IsOpening(kind))
            {
                depth++;
            }
            else if (IsClosing(kind) && depth > 0)
            {
                depth--;
            }
            else if (IsClosing(kind))
            {
                return false;
            }
        }
    }

    private bool AtClose(TokenKind close) =>
        Kind == close || (close == TokenKind.Greater && Kind == TokenKind.GreaterGreater);

    private string DescribeCurrentOf(List<SyntaxElement> skipped) =>
        skipped.Count == 0 ? DescribeCurrent() : $"'{_file.Text.Substring(skipped[0].Span.Start, skipped[0].Span.Length)}'";
}
