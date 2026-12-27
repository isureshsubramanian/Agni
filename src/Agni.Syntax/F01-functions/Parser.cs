using System.Runtime.CompilerServices;
using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    public const int MaxNesting = 100;

    private readonly SourceFile _file;
    private readonly CancellationToken _cancellationToken;
    private readonly List<Token> _tokens;
    private readonly List<Diagnostic> _diagnostics = [];
    private int _position;

    private readonly HashSet<string> _reservedDeclared = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reservedModules = new(StringComparer.Ordinal);
    private int _depth;
    private bool _reportedTooDeep;
    private bool _arrowSkippedInParameters;
    private bool _inCondition;
    private int _lastRealEnd;
    private int _lastErrorTokenIndex = -1;
    private int _useInsertAt;
    private bool _movedUseLine;
    private bool _statementBroken;
    private readonly List<int> _rawIndexes = [];
    private readonly StatementEnds.Feeder? _feeder;
    private int _statementIndent;
    private bool _blockEndsAtElse;
    private int _secondStatementLineStart = -1;
    private readonly int _openBraceCount;
    private readonly int _closeBraceCount;
    private readonly List<TextSpan> _suppressedSemicolonRanges = [];

    private bool BracesNeedClose => _openBraceCount > _closeBraceCount;

    private bool BracesNeedOpen => _openBraceCount < _closeBraceCount;

    private Parser(SourceFile file, IReadOnlyList<Token> tokens, bool linesFromLexer, CancellationToken cancellationToken)
    {
        _file = file;
        _cancellationToken = cancellationToken;
        _tokens = [];
        var raw = new List<Token>();
        bool hasStatementEnds = false;
        foreach (Token token in tokens)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasStatementEnds |= token.Kind == TokenKind.NewLine;
            if (token.Kind == TokenKind.OpenBrace)
            {
                _openBraceCount++;
            }
            else if (token.Kind == TokenKind.CloseBrace)
            {
                _closeBraceCount++;
            }

            _tokens.Add(token);
            if (token.Kind != TokenKind.NewLine)
            {
                raw.Add(token);
            }

            if (token.Kind == TokenKind.EndOfFile)
            {
                break;
            }
        }

        if (_tokens.Count == 0 || _tokens[^1].Kind != TokenKind.EndOfFile)
        {
            var end = new TextSpan(file.Text.Length, 0);
            _tokens.Add(new Token(TokenKind.EndOfFile, end, end));
            raw.Add(_tokens[^1]);
        }

        if (linesFromLexer && hasStatementEnds)
        {
            _tokens.Clear();
            _feeder = new StatementEnds.Feeder(file.Text, raw);
        }
    }

    public static SyntaxTree Parse(SourceFile file) => ParseSource(file, CancellationToken.None);

    public static SyntaxTree ParseSource(SourceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Parse(Lexer.Lex(file, cancellationToken), cancellationToken);
    }

    public static SyntaxTree Parse(LexedFile lexed) => Parse(lexed, CancellationToken.None);

    private static SyntaxTree Parse(LexedFile lexed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lexed);
        var parser = new Parser(lexed.File, lexed.Tokens, linesFromLexer: true, cancellationToken);
        SyntaxNode root = parser.ParseFile();
        IReadOnlyList<Diagnostic> diagnostics = parser.MergeDiagnostics(lexed.Diagnostics);
        return new SyntaxTree(lexed.File, root, ClosingFixCheck.Check(lexed.File, diagnostics, file => ParseDiagnosticsOnly(file, cancellationToken)));
    }

    private static IReadOnlyList<Diagnostic> ParseDiagnosticsOnly(SourceFile file, CancellationToken cancellationToken)
    {
        LexedFile lexed = Lexer.Lex(file, cancellationToken);
        var parser = new Parser(lexed.File, lexed.Tokens, linesFromLexer: true, cancellationToken);
        parser.ParseFile();
        return parser.MergeDiagnostics(lexed.Diagnostics);
    }

    private IReadOnlyList<Diagnostic> MergeDiagnostics(IReadOnlyList<Diagnostic> lexedDiagnostics)
    {
        if (_suppressedSemicolonRanges.Count == 0)
        {
            return [.. lexedDiagnostics, .. _diagnostics];
        }

        return
        [
            .. lexedDiagnostics.Where(d => d.Code != DiagnosticCodes.SemicolonNotUsed.Code
                || !_suppressedSemicolonRanges.Exists(range => d.Location.Span.Start >= range.Start && d.Location.Span.End <= range.End)),
            .. _diagnostics,
        ];
    }

    public static SyntaxTree Parse(SourceFile file, IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tokens);
        var parser = new Parser(file, tokens, linesFromLexer: false, CancellationToken.None);
        SyntaxNode root = parser.ParseFile();
        return new SyntaxTree(file, root, parser._diagnostics);
    }

    private Token Current => TokenAt(_position);

    private TokenKind Kind => Current.Kind;

    private TokenKind PeekKind(int ahead) => TokenAt(_position + ahead).Kind;

    private Token TokenAt(int index)
    {
        while (index >= _tokens.Count && _feeder is { Done: false })
        {
            _feeder.FeedOne(_tokens, _rawIndexes);
        }

        return _tokens[Math.Min(index, _tokens.Count - 1)];
    }

    private bool AtEndOfStatement => Kind is TokenKind.NewLine or TokenKind.CloseBrace or TokenKind.EndOfFile;

    private SyntaxToken Take()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        Token token = Current;
        if (token.Kind == TokenKind.EndOfFile)
        {
            return SyntaxToken.Missing(TokenKind.EndOfFile, MissingPosition());
        }

        _position++;
        if (token.IsMalformed || token.Kind == TokenKind.Unknown)
        {
            _statementBroken = true;
        }

        if (!token.IsSynthetic)
        {
            _lastRealEnd = token.Span.End;
        }

        return new SyntaxToken(token);
    }

    private SyntaxToken? TakeIf(TokenKind kind) => Kind == kind ? Take() : null;

    private int MissingPosition() => _position == 0 ? Current.Span.Start : _lastRealEnd;

    private SyntaxToken Expect(TokenKind kind, SyntaxToken? opening = null)
    {
        if (Kind == kind)
        {
            return Take();
        }

        if (kind == TokenKind.Greater && Kind == TokenKind.GreaterGreater)
        {
            return TakeFirstHalfOfShift();
        }

        return Missing(kind, opening);
    }

    private SyntaxToken ExpectName()
    {
        if (Kind is TokenKind.Name or TokenKind.TypeName)
        {
            return Take();
        }

        return Missing(TokenKind.Name, null);
    }

    private SyntaxToken Missing(TokenKind kind, SyntaxToken? opening)
    {
        int position = MissingPosition();
        SyntaxToken missing = SyntaxToken.Missing(kind, position);
        var at = new TextSpan(position, 0);
        string message = $"{Describe(kind)} is missing here; found {DescribeCurrent()}.";
        if (kind is TokenKind.CloseParen or TokenKind.CloseBracket)
        {
            ResumeLinesAfterMissingClose();
        }

        if (Kind == TokenKind.Unknown || Current.IsMalformed)
        {
            _lastErrorTokenIndex = _position;
            _statementBroken = true;
        }
        else if (IsClosing(kind))
        {
            string text = TokenFacts.FixedText(kind)!;
            IReadOnlyList<RelatedLocation>? related = opening is null || opening.IsMissing
                ? null
                : [new RelatedLocation(new SourceLocation(_file, opening.Span), $"'{TokenFacts.FixedText(opening.Kind)}' opened here")];
            SuggestedFix? fix = kind == TokenKind.CloseBrace && !BracesNeedClose
                ? null
                : new SuggestedFix($"Add '{text}'", [new TextEdit(new SourceLocation(_file, at), text)], kind != TokenKind.CloseBrace);
            Report(DiagnosticCodes.MissingClosingBracket, at, message, related, fix);
        }
        else
        {
            string? fixedText = TokenFacts.FixedText(kind);
            bool suppressBraceFix = kind == TokenKind.OpenBrace && !BracesNeedOpen;
            SuggestedFix? addFix = fixedText is null || suppressBraceFix ? null : AddTokenFix(fixedText, position);
            Report(DiagnosticCodes.MissingToken, at, message, fix: addFix);
        }

        return missing;
    }

    private void ResumeLinesAfterMissingClose()
    {
        if (_feeder is null || Kind == TokenKind.EndOfFile)
        {
            return;
        }

        int rawIndex = -1;
        for (int i = _position; i < _tokens.Count; i++)
        {
            if (_rawIndexes[i] >= 0)
            {
                rawIndex = _rawIndexes[i];
                if (_tokens[i].Span != _feeder.Raw(rawIndex).Span)
                {
                    return;
                }

                break;
            }
        }

        if (rawIndex < 0)
        {
            rawIndex = _feeder.Next;
        }

        _tokens.RemoveRange(_position, _tokens.Count - _position);
        _rawIndexes.RemoveRange(_position, _rawIndexes.Count - _position);
        Token? previous = _position > 0 && _tokens[_position - 1].Kind != TokenKind.NewLine ? _tokens[_position - 1] : null;
        _feeder.Restart(rawIndex, previous, _tokens, _rawIndexes);
    }

    private int IndentOfLineAt(int offset)
    {
        int lineStart = offset;
        while (lineStart > 0 && _file.Text[lineStart - 1] is not ('\n' or '\r'))
        {
            lineStart--;
        }

        int indentEnd = lineStart;
        while (indentEnd < _file.Text.Length && _file.Text[indentEnd] is ' ' or '\t')
        {
            indentEnd++;
        }

        return indentEnd - lineStart;
    }

    private bool StartsNewStatementLine() =>
        Kind != TokenKind.EndOfFile && NextTokenOnNewLine() && IndentOfLineAt(Current.Span.Start) <= _statementIndent;

    private T AtStatementStart<T>(Func<T> parse)
    {
        int outerIndent = _statementIndent;
        _statementIndent = IndentOfLineAt(Current.Span.Start);
        try
        {
            return parse();
        }
        finally
        {
            _statementIndent = outerIndent;
        }
    }

    private SuggestedFix AddTokenFix(string text, int position)
    {
        bool tight = text is ":" or "," or "." or ")" or "]";
        bool word = char.IsAsciiLetter(text[0]);
        bool spaceAfter = word && position < _file.Text.Length && _file.Text[position] is not (' ' or '\t' or '\r' or '\n');
        string replacement = (tight ? string.Empty : " ") + text + (spaceAfter ? " " : string.Empty);
        return new SuggestedFix($"Add '{text}'", [new TextEdit(new SourceLocation(_file, new TextSpan(position, 0)), replacement)], false);
    }

    private SyntaxToken TakeFirstHalfOfShift()
    {
        Token both = Current;
        int middle = both.Span.Start + 1;
        var first = new Token(TokenKind.Greater, new TextSpan(both.Span.Start, 1), TextSpan.FromBounds(both.FullSpan.Start, middle));
        var second = new Token(TokenKind.Greater, new TextSpan(middle, 1), TextSpan.FromBounds(middle, both.FullSpan.End), both.Marks);
        _tokens[_position] = second;
        _lastRealEnd = middle;
        return new SyntaxToken(first);
    }

    private void Report(
        DiagnosticCodeInfo code,
        TextSpan span,
        string message,
        IReadOnlyList<RelatedLocation>? related = null,
        SuggestedFix? fix = null)
    {
        _lastErrorTokenIndex = _position;
        if (_statementBroken)
        {
            return;
        }

        _statementBroken = true;
        _diagnostics.Add(new Diagnostic(
            code.Code,
            Severity.Error,
            message,
            new SourceLocation(_file, span),
            related,
            fix is null ? null : [fix]));
    }

    private T OwnStatement<T>(Func<T> parse)
    {
        bool outer = _statementBroken;
        _statementBroken = false;
        try
        {
            return parse();
        }
        finally
        {
            _statementBroken = outer;
        }
    }

    private void OwnStatement(Action parse) =>
        OwnStatement(() =>
        {
            parse();
            return true;
        });

    private void ReportNotYetSupported(SyntaxToken keyword, string what)
    {
        if (_statementBroken)
        {
            return;
        }

        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NotYetSupported.Code,
            Severity.Error,
            $"{what} not yet supported in this version of the compiler; the text is kept as it is.",
            new SourceLocation(_file, keyword.Span),
            null,
            null));
    }

    private bool KindLaterOnLine(Func<TokenKind, bool> wanted)
    {
        if (NextTokenOnNewLine())
        {
            return false;
        }

        int depth = 0;
        for (int i = _position; ; i++)
        {
            TokenKind kind = TokenAt(i).Kind;
            if (kind is TokenKind.NewLine or TokenKind.EndOfFile
                || (i > _position && LineBreakBetween(TokenAt(i - 1).Span.End, TokenAt(i).Span.Start)))
            {
                return false;
            }

            if (depth == 0 && wanted(kind))
            {
                return true;
            }

            if (kind == TokenKind.OpenBrace || (depth == 0 && IsClosing(kind)))
            {
                return false;
            }

            if (IsOpening(kind))
            {
                depth++;
            }
            else if (IsClosing(kind))
            {
                depth--;
            }
        }
    }

    private bool LineBreakBetween(int from, int to) =>
        to > from && _file.Text.AsSpan(from, to - from).IndexOfAny('\n', '\r') >= 0;

    private SyntaxNode SkipUntil(Func<TokenKind, bool> wanted, DiagnosticCodeInfo code, string message)
    {
        int firstIndex = _position;
        var skipped = new List<SyntaxElement>();
        while (!wanted(Kind) && Kind is not (TokenKind.NewLine or TokenKind.EndOfFile))
        {
            if (IsOpening(Kind))
            {
                skipped.AddRange(TakeBalanced(stopAfterClosing: Kind switch
                {
                    TokenKind.OpenParen => TokenKind.CloseParen,
                    TokenKind.OpenBracket => TokenKind.CloseBracket,
                    _ => TokenKind.CloseBrace,
                }));
                continue;
            }

            skipped.Add(Take());
        }

        return Skip(skipped, code, message, firstIndex)!;
    }

    private SyntaxNode? TakeSameLineRemainder()
    {
        if (AtEndOfStatement || NextTokenOnNewLine() || IsClosing(Kind) || Kind == TokenKind.OpenBrace)
        {
            return null;
        }

        List<SyntaxElement> skipped = TakeBalanced(stopAtOpenBrace: true);
        return skipped.Count == 0 ? null : new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private string TextOf(Token token) => _file.Text.Substring(token.Span.Start, token.Span.Length);

    private static string Describe(TokenKind kind) => kind switch
    {
        TokenKind.Name => "A name",
        TokenKind.TypeName => "A type name",
        TokenKind.TextLiteral => "A text in quotes",
        TokenKind.CheckedTextLiteral => "A checked text literal",
        TokenKind.TextEnd => "The end of the text",
        TokenKind.NewLine => "The end of the line",
        TokenKind.EndOfFile => "The end of the file",
        _ => $"'{TokenFacts.FixedText(kind) ?? kind.ToString()}'",
    };

    private string DescribeCurrent() => Kind switch
    {
        TokenKind.NewLine => "the end of the line",
        TokenKind.EndOfFile => "the end of the file",
        _ => $"'{TextOf(Current)}'",
    };

    private static bool IsOpening(TokenKind kind) => kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace;

    private static bool IsClosing(TokenKind kind) => kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace;

    private List<SyntaxElement> TakeBalanced(bool stopAtComma = false, TokenKind stopAfterClosing = TokenKind.None, bool stopAtOpenBrace = false)
    {
        var taken = new List<SyntaxElement>();
        int depth = 0;
        while (Kind != TokenKind.EndOfFile)
        {
            TokenKind kind = Kind;
            if (depth == 0 && (kind == TokenKind.NewLine || IsClosing(kind) || (stopAtComma && kind == TokenKind.Comma)
                || (stopAtOpenBrace && kind == TokenKind.OpenBrace)))
            {
                break;
            }

            if (IsOpening(kind))
            {
                depth++;
            }
            else if (IsClosing(kind))
            {
                depth--;
            }

            taken.Add(Take());
            if (depth == 0 && kind == stopAfterClosing)
            {
                break;
            }
        }

        return taken;
    }

    private SyntaxNode? Skip(List<SyntaxElement> skipped, DiagnosticCodeInfo code, string message, int firstIndex)
    {
        if (skipped.Count == 0)
        {
            return null;
        }

        Token first = skipped[0].FirstToken.Token;
        bool lexerAlreadyReported = first.Kind == TokenKind.Unknown || first.IsMalformed;
        if (!lexerAlreadyReported && firstIndex != _lastErrorTokenIndex)
        {
            var span = TextSpan.FromBounds(skipped[0].Span.Start, Math.Max(skipped[0].Span.Start, skipped[^1].Span.End));
            SuggestedFix? deleteFix = null;
            if (ReferenceEquals(code, DiagnosticCodes.UnexpectedToken) && span.Length > 0)
            {
                int from = span.Start;
                while (from > 0 && _file.Text[from - 1] is ' ' or '\t')
                {
                    from--;
                }

                deleteFix = new SuggestedFix("Delete it", [new TextEdit(new SourceLocation(_file, TextSpan.FromBounds(from, span.End)), string.Empty)], false);
            }

            Report(code, span, message, fix: deleteFix);
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private SyntaxNode SkipRestOfLine(DiagnosticCodeInfo code, string message)
    {
        int firstIndex = _position;
        var skipped = new List<SyntaxElement>();
        while (true)
        {
            skipped.AddRange(TakeBalanced());
            if (Kind is TokenKind.CloseParen or TokenKind.CloseBracket || (skipped.Count == 0 && Kind != TokenKind.EndOfFile))
            {
                skipped.Add(Take());
                continue;
            }

            break;
        }

        return Skip(skipped, code, message, firstIndex)!;
    }

    private bool EnterNesting()
    {
        _depth++;
        return _depth <= MaxNesting && RuntimeHelpers.TryEnsureSufficientExecutionStack();
    }

    private void LeaveNesting() => _depth--;

    private SyntaxElement ParseCondition(bool allowSemicolonBeforeBlock = false)
    {
        bool outer = _inCondition;
        _inCondition = true;
        SyntaxElement condition = ParseExpression();
        _inCondition = outer;
        if (Kind is not (TokenKind.OpenBrace or TokenKind.NewLine or TokenKind.EndOfFile)
            && !(allowSemicolonBeforeBlock && IsSemicolon(Current) && PeekKind(1) == TokenKind.OpenBrace)
            && KindLaterOnLine(kind => kind == TokenKind.OpenBrace))
        {
            if (Kind == TokenKind.Equal)
            {
                ReportEqualMeantAsComparison("This is a condition");
            }

            SyntaxNode skipped = SkipUntil(
                kind => kind == TokenKind.OpenBrace,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} after the condition; the block in '{{ }}' comes next.{OperatorWordHint()}");
            return new SyntaxNode(SyntaxKind.SkippedTokens, [condition, .. skipped.Children]);
        }

        return condition;
    }

    private void LeaveNesting(int count) => _depth -= count;

    private SyntaxNode SkipTooDeep() =>
        SkipTooLong([], $"This is nested more than {MaxNesting} levels deep; the parser skipped the innermost part. Brackets, blocks and patterns inside each other count toward this limit; a long flat chain of operators, a run of '-' or 'not', or many 'else if' branches does not.");

    private SyntaxNode SkipTooLong(IReadOnlyList<SyntaxElement> before, string message)
    {
        int start = Current.Span.Start;
        var skipped = new List<SyntaxElement>(before);
        skipped.AddRange(TakeBalanced(stopAtComma: true, stopAtOpenBrace: _inCondition));
        if (!_reportedTooDeep)
        {
            _reportedTooDeep = true;
            Report(DiagnosticCodes.NestingTooDeep, new TextSpan(start, 0), message);
        }

        if (skipped.Count == 0)
        {
            skipped.Add(SyntaxToken.Missing(TokenKind.Name, MissingPosition()));
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }
}
