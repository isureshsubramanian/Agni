using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseFile()
    {
        var children = new List<SyntaxElement>();
        bool seenItem = false;
        bool seenHeader = false;

        while (Kind != TokenKind.EndOfFile)
        {
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
            }
            else if (Kind == TokenKind.RefinesKeyword)
            {
                OwnStatement(() =>
                {
                    children.Add(ParseRefinesLine(seenHeader));
                    ReportSecondDeclarationOnLine();
                });
                seenHeader = true;
            }
            else if (Kind == TokenKind.UseKeyword)
            {
                seenHeader = true;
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
            else if (IsItemStart() || RecoverTypeDeclarationKeyword())
            {
                OwnStatement(() => AtStatementStart(() =>
                {
                    children.Add(ParseItem());
                    ReportSecondDeclarationOnLine();
                    return true;
                }));
                seenItem = true;
                seenHeader = true;
            }
            else
            {
                seenHeader = true;
                children.Add(OwnStatement(() => SkipStrayLine(children)));
                SkipToNextDeclaration(children);
            }
        }

        children.Add(new SyntaxToken(Current));
        return new SyntaxNode(SyntaxKind.File, children);
    }

    private bool RecoverTypeDeclarationKeyword()
    {
        if (Kind != TokenKind.Name || PeekKind(1) != TokenKind.TypeName
            || PeekKind(2) != TokenKind.OpenBrace && !(PeekKind(2) == TokenKind.NewLine && PeekKind(3) == TokenKind.OpenBrace)
            || CloseWord(TextOf(Current), BracedTypeWords) is not { } word)
        {
            return false;
        }

        ReportKeywordTypo(DiagnosticCodes.ExpectedItem, word);
        return true;
    }

    private void ReportKeywordTypo(DiagnosticCodeInfo code, string word)
    {
        Token token = Current;
        Report(code, token.Span, $"Agni does not know '{TextOf(token)}' here. Did you mean '{word}'?",
            fix: new SuggestedFix($"Write '{word}'", [new TextEdit(new SourceLocation(_file, token.Span), word)], false));
        _tokens[_position] = new Token(TokenFacts.WordKind(word), token.Span, token.FullSpan, token.Marks);
    }

    private static readonly string[] BracedTypeWords = ["choice", "interface", "record"];

    private static readonly string[] DeclarationWords = ["fn", "test", "record", "choice", "interface", "type", "pub", "async", "foreign", "use"];

    private SyntaxNode SkipStrayLine(List<SyntaxElement> before)
    {
        int firstIndex = _position;
        string message = $"Expected a declaration such as 'fn' or 'test' here; found {DescribeCurrent()}.";
        SuggestedFix? fix = null;
        IReadOnlyList<RelatedLocation>? related = null;
        if (NearRouteHint() is { } hint)
        {
            message += hint;
        }
        else if (Kind is TokenKind.Name or TokenKind.TypeName && CloseWord(TextOf(Current), DeclarationWords) is { } word)
        {
            message += $" Did you mean '{word}'?";
            fix = new SuggestedFix($"Write '{word}'", [new TextEdit(new SourceLocation(_file, Current.Span), word)], false);
        }
        else if (before.OfType<SyntaxNode>().LastOrDefault() is { } previous
            && previous.Kind is SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration
            && previous.LastToken is { IsMissing: false, Kind: TokenKind.CloseBrace } close
            && (IsStatementStart(Kind) || Kind == TokenKind.CloseBrace)
            && IndentOfLineAt(Current.Span.Start) > 0)
        {
            message += " The '}' before it already ends the declaration above, so this line is outside it; check for one '}' too many.";
            related = [new RelatedLocation(new SourceLocation(_file, close.Span), "the declaration ends here")];
        }

        var skipped = new List<SyntaxElement>();
        while (true)
        {
            skipped.AddRange(TakeBalanced());
            if (Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace || (skipped.Count == 0 && Kind != TokenKind.EndOfFile))
            {
                skipped.Add(Take());
                continue;
            }

            break;
        }

        Token first = skipped[0].FirstToken.Token;
        if (first.Kind != TokenKind.Unknown && !first.IsMalformed && firstIndex != _lastErrorTokenIndex)
        {
            var span = TextSpan.FromBounds(skipped[0].Span.Start, Math.Max(skipped[0].Span.Start, skipped[^1].Span.End));
            if (first.Kind == TokenKind.YieldKeyword)
            {
                Report(DiagnosticCodes.YieldOutsideSequence, first.Span,
                    "'yield' must be inside the body of a sequence function returning Seq.",
                    fix: new SuggestedFix("Remove the stray 'yield' statement", [new TextEdit(new SourceLocation(_file, span), string.Empty)], false));
            }
            else
            {
                Report(DiagnosticCodes.ExpectedItem, span, message, related, fix);
            }
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private void SkipToNextDeclaration(List<SyntaxElement> children)
    {
        var quiet = new List<SyntaxElement>();
        while (Kind != TokenKind.EndOfFile && !IsItemStart())
        {
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            quiet.Clear();
            while (Kind is not (TokenKind.NewLine or TokenKind.EndOfFile))
            {
                quiet.AddRange(TakeBalanced());
                if (Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace)
                {
                    quiet.Add(Take());
                }
            }

            if (quiet.Count > 0)
            {
                children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [.. quiet]));
            }
        }
    }

    private static string? CloseWord(string text, IEnumerable<string> words)
    {
        string? found = null;
        foreach (string word in words)
        {
            if (string.Equals(word, text, StringComparison.Ordinal) || !OneEditApart(text, word))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = word;
        }

        return found;
    }

    private static bool OneEditApart(string a, string b)
    {
        if (a.Length == b.Length)
        {
            int first = -1;
            int differences = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    differences++;
                    first = first < 0 ? i : first;
                }
            }

            return differences == 1
                || (differences == 2 && first + 1 < a.Length && a[first] == b[first + 1] && a[first + 1] == b[first]);
        }

        if (Math.Abs(a.Length - b.Length) != 1)
        {
            return false;
        }

        string longer = a.Length > b.Length ? a : b;
        string shorter = a.Length > b.Length ? b : a;
        int skip = 0;
        while (skip < shorter.Length && shorter[skip] == longer[skip])
        {
            skip++;
        }

        return string.Equals(shorter[skip..], longer[(skip + 1)..], StringComparison.Ordinal);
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
        TokenKind.Name => IsRouteStart() || IsTableLineStart() || IsStaticLineStart() || IsAccountsLineStart() || IsAccountMessageStart(),
        TokenKind.OwnedKeyword => IsTableLineStart(),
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
        else if (TokenFacts.IsKeyword(Kind) && PeekKind(1) is TokenKind.NewLine or TokenKind.EndOfFile)
        {
            SyntaxToken word = Take();
            string text = TextOf(word.Token);
            _reservedModules.Add(text);
            Report(
                DiagnosticCodes.MissingToken,
                word.Span,
                $"'{text}' is a reserved word in Agni, so a file named {text}.agni cannot be used as a module. Rename the file, for example to {text}_tools.agni, and write 'use {text}_tools'.");
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [word]));
            children.Add(SyntaxToken.Missing(TokenKind.Name, word.Span.End));
        }
        else
        {
            children.Add(ExpectName());
        }

        return new SyntaxNode(SyntaxKind.UseLine, children);
    }

    private SyntaxNode ParseItem()
    {
        if (IsRouteStart())
        {
            return ParseRoutedFunction();
        }

        if (IsTableLineStart())
        {
            return ParseTableLine();
        }

        if (IsStaticLineStart())
        {
            return ParseStaticLine();
        }

        if (IsAccountsLineStart())
        {
            return ParseAccountsLine();
        }

        if (IsAccountMessageStart())
        {
            return ParseMessageFunction();
        }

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
                return ParseInterface(pub);
            case TokenKind.TypeKeyword:
                return ParseRangeType(pub);
            case TokenKind.KeeperKeyword:
                return ParseKeeper(pub);
            case TokenKind.ForeignKeyword:
                return ParseForeign(pub);
            case TokenKind.LemmaKeyword:
                return ParseLemma(pub);
            case TokenKind.RefinesKeyword:
                return ParseRefinesLine(misplaced: true, pub);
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

    private SyntaxNode ParseRefinesLine(bool misplaced, SyntaxToken? pub = null)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        SyntaxToken keyword = Take();
        children.Add(keyword);
        children.Add(ExpectName());
        if (Kind is not (TokenKind.NewLine or TokenKind.EndOfFile) && !IsItemStart())
        {
            children.Add(SkipUntil(kind => kind is TokenKind.NewLine or TokenKind.EndOfFile,
                DiagnosticCodes.UnexpectedToken, "A 'refines' line contains only the name of a module."));
        }

        var line = new SyntaxNode(SyntaxKind.RefinesLine, children);
        if (misplaced)
        {
            Report(DiagnosticCodes.InvalidRefinesLine, keyword.Span,
                "A file can have one 'refines' line, before every 'use' line and declaration.",
                fix: new SuggestedFix("Remove this 'refines' line or move it to the top if it is the only one",
                    [new TextEdit(new SourceLocation(_file, line.Span), string.Empty)], false));
        }
        else
        {
            _useInsertAt = AfterLine(_lastRealEnd);
        }

        return line;
    }

    private SyntaxNode ParseFunction(SyntaxToken? pub)
    {
        List<SyntaxElement> children = ParseFunctionHeader(pub);
        if (SkipHeaderJunkBeforeBrace("function") is { } junk)
        {
            children.Add(junk);
        }

        if (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace)
        {
            children.Add(Take());
        }

        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.FunctionDeclaration, children);
    }

    private List<SyntaxElement> ParseFunctionHeader(SyntaxToken? pub, bool isInterfaceMember = false)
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

        while (Kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword
            || (!isInterfaceMember && Kind == TokenKind.DecreasesKeyword) || MisspelledPromiseAhead() is not null)
        {
            if (MisspelledPromiseAhead() is { } meant)
            {
                children.Add(SkipMisspelledPromise(meant));
                continue;
            }

            children.Add(Kind == TokenKind.DecreasesKeyword
                ? ParseLoopPromise()
                : ParseFunctionPromise());
        }

        return children;
    }

    private static readonly string[] PromiseWords = ["requires", "ensures", "decreases"];

    private string? MisspelledPromiseAhead()
    {
        int at = Kind == TokenKind.NewLine ? 1 : 0;
        return PeekKind(at) is TokenKind.Name or TokenKind.TypeName && PeekKind(at + 1) is not (TokenKind.OpenParen or TokenKind.NewLine or TokenKind.EndOfFile or TokenKind.OpenBrace)
            ? CloseWord(TextOf(TokenAt(_position + at)), PromiseWords)
            : null;
    }

    private SyntaxNode SkipMisspelledPromise(string meant) =>
        OwnStatement(() =>
        {
            var skipped = new List<SyntaxElement>();
            if (Kind == TokenKind.NewLine)
            {
                skipped.Add(Take());
            }

            SyntaxToken word = Take();
            skipped.Add(word);
            Report(
                DiagnosticCodes.UnexpectedToken,
                word.Span,
                $"'{TextOf(word.Token)}' is not a word Agni knows here. Did you mean '{meant}'?",
                fix: new SuggestedFix($"Write '{meant}'", [new TextEdit(new SourceLocation(_file, word.Span), meant)], false));
            skipped.AddRange(TakeBalanced(stopAtOpenBrace: true));
            return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
        });

    private SyntaxNode? SkipHeaderJunkBeforeBrace(string what)
    {
        if (Kind is TokenKind.OpenBrace or TokenKind.NewLine or TokenKind.EndOfFile || !OpenBraceAhead())
        {
            return null;
        }

        int firstIndex = _position;
        string message = $"Unexpected {DescribeCurrent()} in the {what} header; the body in '{{ }}' comes next.{OperatorWordHint()}";
        var skipped = new List<SyntaxElement>();
        while (Kind is not (TokenKind.OpenBrace or TokenKind.EndOfFile))
        {
            if (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace)
            {
                break;
            }

            skipped.AddRange(Kind == TokenKind.NewLine ? [Take()] : TakeBalanced(stopAtOpenBrace: true));
            if (Kind is TokenKind.CloseParen or TokenKind.CloseBracket)
            {
                skipped.Add(Take());
            }
        }

        return Skip(skipped, DiagnosticCodes.UnexpectedToken, message, firstIndex);
    }

    private bool OpenBraceAhead()
    {
        int depth = 0;
        bool newLineSeen = false;
        for (int i = _position; ; i++)
        {
            TokenKind kind = TokenAt(i).Kind;
            if (kind == TokenKind.EndOfFile)
            {
                return false;
            }

            if (kind == TokenKind.NewLine)
            {
                if (newLineSeen || depth > 0)
                {
                    return false;
                }

                newLineSeen = true;
                continue;
            }

            if (newLineSeen && depth == 0)
            {
                return kind == TokenKind.OpenBrace;
            }

            if (kind == TokenKind.OpenBrace && depth == 0)
            {
                return true;
            }

            if (kind is TokenKind.OpenParen or TokenKind.OpenBracket)
            {
                depth++;
            }
            else if (kind is TokenKind.CloseParen or TokenKind.CloseBracket)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (kind == TokenKind.CloseBrace)
            {
                return false;
            }
        }
    }

    private SyntaxNode ParseFunctionPromise() =>
        OwnStatement(() =>
        {
            var children = new List<SyntaxElement> { Take(), ParseExpression() };
            if (Kind == TokenKind.Equal && !NextTokenOnNewLine())
            {
                ReportEqualMeantAsComparison("A promise is a condition");
                children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, TakeBalanced(stopAtOpenBrace: true)));
            }
            else if (Kind is TokenKind.Name or TokenKind.TypeName && !NextTokenOnNewLine() && OperatorWordHint() is { Length: > 0 } hint)
            {
                Report(DiagnosticCodes.UnexpectedToken, Current.Span, $"Unexpected {DescribeCurrent()} in the promise.{hint}");
                children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, TakeBalanced(stopAtOpenBrace: true)));
            }

            return new SyntaxNode(SyntaxKind.Promise, children);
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

        if (Kind == TokenKind.FatArrow && LooksLikeReturnTypeAfterFatArrow())
        {
            SyntaxToken fat = Take();
            bool certain = PeekKind(1) == TokenKind.OpenBrace && PeekKind(0) == TokenKind.TypeName;
            Report(
                DiagnosticCodes.UnexpectedToken,
                fat.Span,
                "The type a function gives back is written after '->', not '=>'.",
                fix: new SuggestedFix("Write '->'", [new TextEdit(new SourceLocation(_file, fat.Span), "->")], certain));
            return new SyntaxNode(SyntaxKind.ReturnType, [new SyntaxNode(SyntaxKind.SkippedTokens, [fat]), SyntaxToken.Missing(TokenKind.Arrow, fat.Span.End), ParseType()]);
        }

        if (arrowWasInside && Kind is TokenKind.TypeName or TokenKind.Name && !NextTokenOnNewLine())
        {
            return new SyntaxNode(SyntaxKind.ReturnType, [SyntaxToken.Missing(TokenKind.Arrow, MissingPosition()), ParseType()]);
        }

        return null;
    }

    private bool LooksLikeReturnTypeAfterFatArrow()
    {
        TokenKind first = PeekKind(1);
        if (first is not (TokenKind.TypeName or TokenKind.Name or TokenKind.FnKeyword))
        {
            return false;
        }

        int i = _position + 1;
        if (first == TokenKind.FnKeyword)
        {
            if (TokenAt(i + 1).Kind != TokenKind.OpenParen)
            {
                return false;
            }

            i += 2;
            int parenDepth = 1;
            while (parenDepth > 0)
            {
                TokenKind kind = TokenAt(i++).Kind;
                if (kind is TokenKind.EndOfFile or TokenKind.NewLine)
                {
                    return false;
                }

                if (kind == TokenKind.OpenParen)
                {
                    parenDepth++;
                }
                else if (kind == TokenKind.CloseParen)
                {
                    parenDepth--;
                }
            }

            if (TokenAt(i).Kind == TokenKind.Arrow)
            {
                i++;
                if (TokenAt(i).Kind is not (TokenKind.TypeName or TokenKind.Name))
                {
                    return false;
                }

                i++;
            }
        }
        else
        {
            i++;
            if (TokenAt(i).Kind == TokenKind.Dot && TokenAt(i + 1).Kind == TokenKind.TypeName)
            {
                i += 2;
            }

            if (TokenAt(i).Kind == TokenKind.Less)
            {
                int angleDepth = 1;
                i++;
                while (angleDepth > 0)
                {
                    TokenKind kind = TokenAt(i++).Kind;
                    if (kind is TokenKind.EndOfFile or TokenKind.NewLine or TokenKind.OpenBrace or TokenKind.CloseBrace)
                    {
                        return false;
                    }

                    if (kind == TokenKind.Less)
                    {
                        angleDepth++;
                    }
                    else if (kind == TokenKind.Greater)
                    {
                        angleDepth--;
                    }
                    else if (kind == TokenKind.GreaterGreater)
                    {
                        angleDepth -= 2;
                    }
                }
            }

            if (TokenAt(i).Kind == TokenKind.Question)
            {
                i++;
            }
        }

        TokenKind after = TokenAt(i).Kind;
        if (after is TokenKind.OpenBrace or TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.DecreasesKeyword)
        {
            return true;
        }

        if (after == TokenKind.NewLine && first == TokenKind.TypeName)
        {
            TokenKind nextLine = TokenAt(i + 1).Kind;
            return nextLine is TokenKind.OpenBrace or TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword
                or TokenKind.DecreasesKeyword or TokenKind.FnKeyword or TokenKind.CloseBrace;
        }

        return false;
    }

    private bool LaterOnLineIs(TokenKind wanted)
    {
        int end = _file.Text.IndexOf('\n', Current.Span.Start);
        string line = _file.Text[Current.Span.Start..(end < 0 ? _file.Text.Length : end)];
        return line.Contains(TokenFacts.FixedText(wanted)!, StringComparison.Ordinal);
    }

    private SyntaxNode ParseParameters()
    {
        _arrowSkippedInParameters = false;
        SyntaxNode? wrongOpen = null;
        SyntaxToken open;
        if (Kind is TokenKind.OpenBrace or TokenKind.OpenBracket && PeekKind(1) is TokenKind.Name or TokenKind.CloseParen && LaterOnLineIs(TokenKind.CloseParen))
        {
            open = SyntaxToken.Missing(TokenKind.OpenParen, Current.Span.Start);
            Report(
                DiagnosticCodes.MissingToken,
                Current.Span,
                $"The parameters are written in '( )'; found {DescribeCurrent()} where '(' belongs.",
                fix: new SuggestedFix("Write '('", [new TextEdit(new SourceLocation(_file, Current.Span), "(")], false));
            wrongOpen = new SyntaxNode(SyntaxKind.SkippedTokens, [Take()]);
            ResumeLinesAfterMissingClose();
        }
        else
        {
            open = Expect(TokenKind.OpenParen);
        }

        var children = new List<SyntaxElement> { open };
        if (wrongOpen is not null)
        {
            children.Add(wrongOpen);
        }

        if (!open.IsMissing || wrongOpen is not null || (StartsParameter(Kind) && ClosesLaterOnLine(TokenKind.CloseParen)))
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
        ParseParameterSource(children);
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

        if (SkipHeaderJunkBeforeBrace("test") is { } junk)
        {
            children.Add(junk);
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

        if (children[0] is SyntaxToken { Kind: TokenKind.Name } && Kind == TokenKind.Dot)
        {
            children.Add(Take());
            children.Add(ExpectName());
        }

        if (Kind == TokenKind.Less)
        {
            children.Add(ParseDataTypeArguments());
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
                int before = _position;
                into.Add(Missing(TokenKind.Comma, null));
                into.Add(parseElement());
                if (_position > before)
                {
                    continue;
                }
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
