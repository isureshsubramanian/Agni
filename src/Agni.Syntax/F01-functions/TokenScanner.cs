using System.Globalization;
using System.Text;
using TextBoundary = Agni.Runtime.TextBoundary;
using Agni.Diagnostics;

namespace Agni.Syntax;

internal sealed partial class TokenScanner
{
    private readonly SourceFile _file;
    private readonly string _text;
    private readonly List<Token> _tokens = [];
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly StringBuilder _textValue = new();
    private readonly List<OpenHole> _holes = [];
    private int _pos;
    private int _tokenIndex;
    private TokenKind _kind;
    private TokenMarks _marks;
    private ulong _integerValue;
    private double _floatValue;
    private string? _decodedText;

    public TokenScanner(SourceFile file, CancellationToken cancellationToken = default)
        : this(file, 0, cancellationToken)
    {
    }

    private TokenScanner(SourceFile file, int fixDepth, CancellationToken cancellationToken)
    {
        _file = file;
        _text = file.Text;
        _fixDepth = fixDepth;
        _cancellationToken = cancellationToken;
    }

    private readonly int _fixDepth;

    private readonly CancellationToken _cancellationToken;

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public List<Token> Scan()
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            int fullStart = _pos;
            SkipLeadingTrivia();
            if (_pos >= _text.Length)
            {
                _tokens.Add(new Token(TokenKind.EndOfFile, new TextSpan(_pos, 0), TextSpan.FromBounds(fullStart, _pos)));
                return _tokens;
            }

            int start = _pos;
            _tokenIndex = _tokens.Count;
            _kind = TokenKind.Unknown;
            _marks = TokenMarks.None;
            _integerValue = 0;
            _floatValue = 0;
            _decodedText = null;
            ScanToken();
            int end = _pos;
            if (_kind != TokenKind.Unknown)
            {
                RefuseHidden(start, "text", ". If the program needs one, write it as an escape");
            }

            SkipTrailingTrivia();
            _tokens.Add(new Token(
                _kind,
                TextSpan.FromBounds(start, end),
                TextSpan.FromBounds(fullStart, _pos),
                _marks,
                _integerValue,
                _floatValue,
                _decodedText));
        }
    }

    private static bool IsLineBreak(char c) => c is '\n' or '\r';

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private bool At(int index, char c) => index < _text.Length && _text[index] == c;

    private bool AtLineEnd(int index) => index >= _text.Length || IsLineBreak(_text[index]);

    private void SkipLeadingTrivia()
    {
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (c is ' ' or '\t' or '\n' or '\r' || (c == '\uFEFF' && _pos == 0))
            {
                _pos++;
            }
            else if (c == '/' && At(_pos + 1, '/'))
            {
                SkipComment();
            }
            else
            {
                return;
            }
        }
    }

    private void SkipTrailingTrivia()
    {
        while (_pos < _text.Length && _text[_pos] is ' ' or '\t')
        {
            _pos++;
        }

        if (At(_pos, '/') && At(_pos + 1, '/'))
        {
            SkipComment();
        }

        if (_holes.Count > 0 && AtLineEnd(_pos))
        {
            CloseHolesAtLineEnd();
        }

        if (_pos < _text.Length && IsLineBreak(_text[_pos]))
        {
            _pos += _text[_pos] == '\r' && At(_pos + 1, '\n') ? 2 : 1;
            _marks |= TokenMarks.EndsLine;
        }
    }

    private void SkipComment()
    {
        int start = _pos;
        while (!AtLineEnd(_pos))
        {
            _pos++;
        }

        RefuseHidden(start, "comment", string.Empty);
    }

    private void RefuseHidden(int start, string place, string advice)
    {
        IReadOnlyList<(int Start, int Length, int Value)> hidden = HiddenCharacters.Find(_text.AsSpan(start, _pos - start));
        if (hidden.Count == 0)
        {
            return;
        }

        var kept = new StringBuilder();
        for (int i = 0; i + 1 < hidden.Count; i++)
        {
            int after = hidden[i].Start + hidden[i].Length;
            kept.Append(_text, start + after, hidden[i + 1].Start - after);
        }

        (int from, int length, int value) = hidden[0];
        TextSpan all = TextSpan.FromBounds(start + from, start + hidden[^1].Start + hidden[^1].Length);
        string escape = place == "text" ? $", as in \\u{{{value:X}}}" : string.Empty;
        Report(
            DiagnosticCodes.HiddenCharacter,
            new TextSpan(start + from, length),
            string.Create(CultureInfo.InvariantCulture,
                $"This {place} has {hidden.Count} hidden character{(hidden.Count == 1 ? string.Empty : "s")} that a reader cannot see (first: U+{value:X4}). Delete {(hidden.Count == 1 ? "it" : "them")}{advice}{escape}."),
            Fix(hidden.Count == 1 ? "Delete the hidden character" : "Delete the hidden characters", all, kept.ToString(), machineSafe: false));
    }

    private void ScanToken()
    {
        char c = _text[_pos];
        if (char.IsAsciiLetter(c) || c == '_')
        {
            int start = _pos;
            while (_pos < _text.Length && IsWordChar(_text[_pos]))
            {
                _pos++;
            }

            if (At(_pos, '"') && TokenFacts.WordKind(_text.AsSpan(start, _pos - start)) == TokenKind.Name
                && _text.AsSpan(start, _pos - start) is not ("json" or "package"))
            {
                ScanCheckedText();
                return;
            }

            _kind = TokenFacts.WordKind(_text.AsSpan(start, _pos - start));
        }
        else if (char.IsAsciiDigit(c))
        {
            ScanNumber();
        }
        else if (c == '"')
        {
            ScanTextSegment(continuesText: false, _pos);
        }
        else if (c == '{')
        {
            _pos++;
            _kind = TokenKind.OpenBrace;
            if (_holes.Count > 0)
            {
                _holes[^1] = _holes[^1] with { BraceDepth = _holes[^1].BraceDepth + 1 };
            }
        }
        else if (c == '}')
        {
            if (_holes.Count > 0 && _holes[^1].BraceDepth == 0)
            {
                OpenHole hole = _holes[^1];
                _holes.RemoveAt(_holes.Count - 1);
                ScanTextSegment(continuesText: true, hole.TextStart);
            }
            else
            {
                if (_holes.Count > 0)
                {
                    _holes[^1] = _holes[^1] with { BraceDepth = _holes[^1].BraceDepth - 1 };
                }

                _pos++;
                _kind = TokenKind.CloseBrace;
            }
        }
        else if (!TryScanOperator(c))
        {
            ScanUnknown();
        }
    }

    private bool TryScanOperator(char c)
    {
        char next = _pos + 1 < _text.Length ? _text[_pos + 1] : '\0';
        (TokenKind kind, int length) = c switch
        {
            '+' => next == '=' ? (TokenKind.PlusEqual, 2) : (TokenKind.Plus, 1),
            '-' => next switch
            {
                '=' => (TokenKind.MinusEqual, 2),
                '>' => (TokenKind.Arrow, 2),
                _ => (TokenKind.Minus, 1),
            },
            '*' => next == '=' ? (TokenKind.StarEqual, 2) : (TokenKind.Star, 1),
            '/' => next == '=' ? (TokenKind.SlashEqual, 2) : (TokenKind.Slash, 1),
            '%' => next == '=' ? (TokenKind.PercentEqual, 2) : (TokenKind.Percent, 1),
            '=' => next switch
            {
                '=' => (TokenKind.EqualEqual, 2),
                '>' => (TokenKind.FatArrow, 2),
                _ => (TokenKind.Equal, 1),
            },
            '!' => next == '=' ? (TokenKind.BangEqual, 2) : (TokenKind.None, 0),
            '<' => next switch
            {
                '=' => (TokenKind.LessEqual, 2),
                '<' => (TokenKind.LessLess, 2),
                _ => (TokenKind.Less, 1),
            },
            '>' => next switch
            {
                '=' => (TokenKind.GreaterEqual, 2),
                '>' => (TokenKind.GreaterGreater, 2),
                _ => (TokenKind.Greater, 1),
            },
            '&' => (TokenKind.Ampersand, 1),
            '|' => (TokenKind.Bar, 1),
            '^' => (TokenKind.Caret, 1),
            '~' => (TokenKind.Tilde, 1),
            '.' => next == '.' ? (TokenKind.DotDot, 2) : (TokenKind.Dot, 1),
            '?' => (TokenKind.Question, 1),
            ':' => (TokenKind.Colon, 1),
            ',' => (TokenKind.Comma, 1),
            '(' => (TokenKind.OpenParen, 1),
            ')' => (TokenKind.CloseParen, 1),
            '[' => (TokenKind.OpenBracket, 1),
            ']' => (TokenKind.CloseBracket, 1),
            _ => (TokenKind.None, 0),
        };

        if (length == 0)
        {
            return false;
        }

        _kind = kind;
        _pos += length;
        return true;
    }

    private void ScanUnknown()
    {
        int start = _pos;
        _kind = TokenKind.Unknown;
        _marks |= TokenMarks.Malformed;
        if (_text[_pos] == ';')
        {
            _pos++;
            int after = _pos;
            while (after < _text.Length && _text[after] is ' ' or '\t')
            {
                after++;
            }

            bool endsLine = AtLineEnd(after) || (At(after, '/') && At(after + 1, '/'));
            Report(
                DiagnosticCodes.SemicolonNotUsed,
                new TextSpan(start, 1),
                "Agni ends a statement at the end of its line, so this semicolon is not needed.",
                Fix("Delete the semicolon", new TextSpan(start, 1), string.Empty, endsLine));
            return;
        }

        int value = _text[_pos];
        if (Rune.DecodeFromUtf16(_text.AsSpan(_pos), out Rune rune, out int consumed) == System.Buffers.OperationStatus.Done)
        {
            value = rune.Value;
            _pos += consumed;
        }
        else
        {
            _pos++;
        }

        string shown = value < 0x20 || value == 0x7F || (value >= 0xD800 && value <= 0xDFFF)
            ? string.Empty
            : $"'{_text.AsSpan(start, _pos - start)}' ";
        TextSpan span = TextSpan.FromBounds(start, _pos);
        Report(
            DiagnosticCodes.UnknownCharacter,
            span,
            $"The character {shown}(U+{value:X4}) is not part of Agni outside text and comments.",
            Fix("Delete the character", span, string.Empty, machineSafe: false));
    }

    private void ScanTextSegment(bool continuesText, int textStart)
    {
        _pos++;
        _textValue.Clear();
        while (true)
        {
            if (AtLineEnd(_pos))
            {
                _kind = continuesText ? TokenKind.TextEnd : TokenKind.TextLiteral;
                _marks |= TokenMarks.Malformed;
                _decodedText = TextBoundary.RepairText(_textValue.ToString());
                if (_holes.Count == 0)
                {
                    Report(
                        DiagnosticCodes.TextNotClosed,
                        TextSpan.FromBounds(textStart, _pos),
                        "This text has no closing double quote before the end of the line.",
                        Fix("Add the closing double quote", new TextSpan(_pos, 0), "\"", machineSafe: true));
                }

                return;
            }

            char c = _text[_pos];
            if (c == '"')
            {
                _pos++;
                _kind = continuesText ? TokenKind.TextEnd : TokenKind.TextLiteral;
                _decodedText = TextBoundary.RepairText(_textValue.ToString());
                return;
            }

            if (c == '{')
            {
                _pos++;
                _kind = continuesText ? TokenKind.TextMiddle : TokenKind.TextStart;
                _decodedText = TextBoundary.RepairText(_textValue.ToString());
                _holes.Add(new OpenHole(textStart, _tokenIndex, 0));
                return;
            }

            if (c == '\\')
            {
                ScanEscape();
                continue;
            }

            _textValue.Append(c);
            _pos++;
        }
    }

    private void ScanEscape()
    {
        int start = _pos;
        _pos++;
        if (AtLineEnd(_pos))
        {
            _marks |= TokenMarks.Malformed;
            Report(
                DiagnosticCodes.UnknownEscape,
                new TextSpan(start, 1),
                "A backslash at the end of a line starts no escape.",
                Fix("Keep the backslash itself", new TextSpan(start, 1), "\\\\", machineSafe: false));
            return;
        }

        char c = _text[_pos];
        char? simple = c switch
        {
            '"' => '"',
            '\\' => '\\',
            'n' => '\n',
            't' => '\t',
            '{' => '{',
            '}' => '}',
            _ => null,
        };

        if (simple is char decoded)
        {
            _pos++;
            _textValue.Append(decoded);
            return;
        }

        if (c == 'u')
        {
            ScanCharacterNumber(start);
            return;
        }

        _pos += char.IsHighSurrogate(c) && _pos + 1 < _text.Length && char.IsLowSurrogate(_text[_pos + 1]) ? 2 : 1;
        _marks |= TokenMarks.Malformed;
        _textValue.Append(_text, start, _pos - start);
        Report(
            DiagnosticCodes.UnknownEscape,
            TextSpan.FromBounds(start, _pos),
            $"'{_text.AsSpan(start, _pos - start)}' is not an escape. The escapes are \\\" \\\\ \\n \\t \\{{ \\}} and \\u{{...}}.",
            c == 'r'
                ? Fix("Write a carriage return as \\u{D}", new TextSpan(start, 2), "\\u{D}", machineSafe: false)
                : Fix("Keep the backslash itself", new TextSpan(start, 1), "\\\\", machineSafe: false));
    }

    private void ScanCharacterNumber(int start)
    {
        _pos++;
        bool valid = false;
        int value = 0;
        if (At(_pos, '{'))
        {
            _pos++;
            int digitsStart = _pos;
            while (_pos < _text.Length && char.IsAsciiHexDigit(_text[_pos]))
            {
                _pos++;
            }

            int digits = _pos - digitsStart;
            bool closed = At(_pos, '}');
            if (closed)
            {
                _pos++;
            }

            if (closed && digits is >= 1 and <= 6)
            {
                value = int.Parse(_text.AsSpan(digitsStart, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                valid = Rune.IsValid(value);
            }
        }

        if (valid)
        {
            Span<char> buffer = stackalloc char[2];
            int written = new Rune(value).EncodeToUtf16(buffer);
            _textValue.Append(buffer[..written]);
            return;
        }

        _marks |= TokenMarks.Malformed;
        _textValue.Append(_text, start, _pos - start);
        string escape = _text.Substring(start, _pos - start);
        string message = value is >= 0xD800 and <= 0xDFFF
            ? $"'{escape}' does not name a character: numbers D800 to DFFF are surrogate halves, which .NET uses only in pairs to store other characters. Write the character's own number, as in \\u{{1F600}}."
            : value > 0x10FFFF
                ? $"'{escape}' does not name a character: the largest character number is 10FFFF."
                : $"'{escape}' does not name a character. Write \\u{{ then one to six hexadecimal digits then }}, as in \\u{{1F600}}.";
        Report(DiagnosticCodes.BadCharacterEscape, TextSpan.FromBounds(start, _pos), message, null);
    }

    private void CloseHolesAtLineEnd()
    {
        var closing = new StringBuilder();
        for (int i = _holes.Count - 1; i >= 0; i--)
        {
            closing.Append('}', _holes[i].BraceDepth).Append("}\"");
        }

        Report(
            DiagnosticCodes.TextInsertNotClosed,
            TextSpan.FromBounds(_holes[0].TextStart, _pos),
            "The line ended inside a value inserted into a text; the } and the closing double quote are missing.",
            Fix("Close the inserted value and the text", new TextSpan(_pos, 0), closing.ToString(), machineSafe: false));

        foreach (OpenHole hole in _holes)
        {
            if (hole.TokenIndex == _tokenIndex)
            {
                _marks |= TokenMarks.Malformed;
            }
            else
            {
                _tokens[hole.TokenIndex] = _tokens[hole.TokenIndex].WithMarks(_tokens[hole.TokenIndex].Marks | TokenMarks.Malformed);
            }
        }

        _holes.Clear();
    }

    private SuggestedFix Fix(string title, TextSpan span, string replacement, bool machineSafe) =>
        new(title, [new TextEdit(new SourceLocation(_file, span), replacement)], machineSafe);

    private void Report(DiagnosticCodeInfo code, TextSpan span, string message, SuggestedFix? fix) =>
        _diagnostics.Add(new Diagnostic(
            code.Code,
            Severity.Error,
            message,
            new SourceLocation(_file, span),
            fixes: fix is null ? null : [fix]));

    private readonly record struct OpenHole(int TextStart, int TokenIndex, int BraceDepth);
}
