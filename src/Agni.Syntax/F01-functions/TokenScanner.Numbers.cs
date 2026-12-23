using System.Globalization;
using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

internal sealed partial class TokenScanner
{
    private const ulong LargestIntegerMagnitude = 9223372036854775808UL;

    private void ScanNumber()
    {
        int start = _pos;
        char second = _pos + 1 < _text.Length ? _text[_pos + 1] : '\0';
        if (_text[_pos] == '0' && second is 'x' or 'X' or 'b' or 'B')
        {
            ScanPrefixedNumber(start, second);
        }
        else
        {
            ScanDecimalNumber(start);
        }
    }

    private void ScanPrefixedNumber(int start, char prefix)
    {
        int radix = prefix is 'x' or 'X' ? 16 : 2;
        _pos += 2;
        int digitsStart = _pos;
        while (_pos < _text.Length && IsWordChar(_text[_pos]))
        {
            _pos++;
        }

        _kind = TokenKind.IntegerLiteral;
        var shape = new NumberShape(start, _pos, radix) { PrefixIsUpper = char.IsAsciiLetterUpper(prefix) };
        bool anyDigit = false;
        for (int i = digitsStart; i < _pos; i++)
        {
            char c = _text[i];
            if (c == '_')
            {
                continue;
            }

            if (IsDigitOf(c, radix))
            {
                anyDigit = true;
            }
            else
            {
                shape.Problem ??= $"'{c}' is not a {(radix == 16 ? "hexadecimal" : "binary")} digit.";
            }
        }

        if (!anyDigit)
        {
            shape.Problem ??= $"0{prefix} must be followed by at least one digit.";
        }

        if (shape.Problem is null)
        {
            _integerValue = Accumulate(digitsStart, _pos, radix, out bool tooBig);
            shape.TooBig = tooBig;
        }

        ReportNumberProblems(shape);
    }

    private void ScanDecimalNumber(int start)
    {
        SkipDigitsAndUnderscores();
        var shape = new NumberShape(start, 0, 10);
        if (At(_pos, '.') && _pos + 1 < _text.Length && char.IsAsciiDigit(_text[_pos + 1]))
        {
            shape.IsFloat = true;
            _pos++;
            SkipDigitsAndUnderscores();
        }

        if (_pos < _text.Length && _text[_pos] is 'e' or 'E')
        {
            int afterE = _pos + 1;
            if (afterE < _text.Length && _text[afterE] is '+' or '-')
            {
                afterE++;
            }

            if (afterE < _text.Length && char.IsAsciiDigit(_text[afterE]))
            {
                shape.ExponentAt = _pos;
                shape.ExponentIsUpper = _text[_pos] == 'E';
                shape.ExponentHasPlus = _text[_pos + 1] == '+';
                shape.MissingFraction = !shape.IsFloat;
                shape.IsFloat = true;
                _pos = afterE;
                SkipDigitsAndUnderscores();
            }
        }

        int junkStart = _pos;
        while (_pos < _text.Length && IsWordChar(_text[_pos]))
        {
            _pos++;
        }

        shape.End = _pos;
        if (_pos > junkStart)
        {
            shape.Problem = $"'{_text.AsSpan(junkStart, _pos - junkStart)}' follows the number directly; put a space between them, or remove it.";
        }

        _kind = shape.IsFloat ? TokenKind.FloatLiteral : TokenKind.IntegerLiteral;
        if (shape.Problem is null)
        {
            if (shape.IsFloat)
            {
                _floatValue = ParseFloat(start, _pos);
                shape.TooBig = double.IsInfinity(_floatValue);
            }
            else
            {
                _integerValue = Accumulate(start, _pos, 10, out bool tooBig);
                shape.TooBig = tooBig;
            }
        }

        ReportNumberProblems(shape);
    }

    private void SkipDigitsAndUnderscores()
    {
        while (_pos < _text.Length && (char.IsAsciiDigit(_text[_pos]) || _text[_pos] == '_'))
        {
            _pos++;
        }
    }

    private static bool IsDigitOf(char c, int radix) => radix switch
    {
        2 => c is '0' or '1',
        16 => char.IsAsciiHexDigit(c),
        _ => char.IsAsciiDigit(c),
    };

    private ulong Accumulate(int start, int end, int radix, out bool tooBig)
    {
        tooBig = false;
        ulong value = 0;
        for (int i = start; i < end; i++)
        {
            char c = _text[i];
            if (c == '_')
            {
                continue;
            }

            ulong digit = (ulong)(char.IsAsciiDigit(c) ? c - '0' : char.ToLowerInvariant(c) - 'a' + 10);
            if (value > (LargestIntegerMagnitude - digit) / (ulong)radix)
            {
                tooBig = true;
                return 0;
            }

            value = (value * (ulong)radix) + digit;
        }

        return value;
    }

    private double ParseFloat(int start, int end)
    {
        int length = end - start;
        Span<char> buffer = length <= 256 ? stackalloc char[length] : new char[length];
        int written = 0;
        for (int i = start; i < end; i++)
        {
            if (_text[i] != '_')
            {
                buffer[written++] = _text[i];
            }
        }

        return double.Parse(buffer[..written], NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private bool UnderscoreIsMisplaced(int index, NumberShape shape) =>
        index == shape.Start
        || index + 1 >= shape.End
        || !IsDigitOf(_text[index - 1], shape.Radix)
        || !IsDigitOf(_text[index + 1], shape.Radix);

    private void ReportNumberProblems(NumberShape shape)
    {
        TextSpan span = TextSpan.FromBounds(shape.Start, shape.End);
        if (shape.Problem is not null)
        {
            _marks |= TokenMarks.Malformed;
            Report(DiagnosticCodes.MalformedNumber, span, shape.Problem, null);
            return;
        }

        bool spelling = shape.PrefixIsUpper || shape.ExponentIsUpper || shape.ExponentHasPlus || shape.MissingFraction;
        bool misplacedUnderscore = false;
        for (int i = shape.Start; i < shape.End; i++)
        {
            if (_text[i] == '_' && UnderscoreIsMisplaced(i, shape))
            {
                misplacedUnderscore = true;
                break;
            }
        }

        if (spelling || misplacedUnderscore)
        {
            _marks |= TokenMarks.Malformed;
            string canonical = CanonicalNumber(shape);
            if (spelling)
            {
                Report(
                    DiagnosticCodes.MalformedNumber,
                    span,
                    $"Agni writes this number as {canonical}: a small x or b after 0, a decimal point before the exponent, and a small e with no plus sign.",
                    Fix($"Write {canonical}", span, canonical, machineSafe: !shape.TooBig && LexesAsOneCleanNumber(canonical)));
            }
            else
            {
                Report(
                    DiagnosticCodes.MisplacedUnderscore,
                    span,
                    "An underscore in a number must stand between two digits.",
                    Fix($"Write {canonical}", span, canonical, machineSafe: !shape.TooBig && LexesAsOneCleanNumber(canonical)));
            }

            return;
        }

        if (shape.Radix == 10 && HasLeadingZero(shape))
        {
            _marks |= TokenMarks.Malformed;
            string trimmed = WithoutLeadingZeros(shape);
            Report(
                DiagnosticCodes.LeadingZero,
                span,
                $"A number does not start with 0 before its other digits; write {trimmed}.",
                Fix($"Write {trimmed}", span, trimmed, machineSafe: !shape.TooBig && LexesAsOneCleanNumber(trimmed)));
            return;
        }

        if (shape.TooBig)
        {
            _marks |= TokenMarks.Malformed;
            if (shape.IsFloat)
            {
                Report(DiagnosticCodes.DecimalNumberTooBig, span, "This Float is too big; the largest is about 1.8e308.", null);
            }
            else
            {
                Report(DiagnosticCodes.WholeNumberTooBig, span, "This whole number does not fit in 64 bits; the largest Int is 9223372036854775807.", null);
            }
        }
    }

    private bool LexesAsOneCleanNumber(string number)
    {
        if (_fixDepth >= 3)
        {
            return false;
        }

        var scanner = new TokenScanner(new SourceFile(_file.Path, number), _fixDepth + 1, _cancellationToken);
        List<Token> tokens = scanner.Scan();
        return scanner.Diagnostics.Count == 0
            && tokens.Count(t => t.Kind != TokenKind.EndOfFile) == 1
            && tokens[0].Span.Length == number.Length;
    }

    private int WholePartEnd(NumberShape shape)
    {
        int end = shape.Start;
        while (end < shape.End && end != shape.ExponentAt && _text[end] != '.')
        {
            end++;
        }

        return end;
    }

    private bool HasLeadingZero(NumberShape shape) =>
        _text[shape.Start] == '0' && WholePartEnd(shape) - shape.Start > 1;

    private string WithoutLeadingZeros(NumberShape shape)
    {
        int wholeEnd = WholePartEnd(shape);
        int first = shape.Start;
        while (first < wholeEnd && _text[first] is '0' or '_')
        {
            first++;
        }

        string whole = first == wholeEnd ? "0" : _text[first..wholeEnd];
        return whole + _text[wholeEnd..shape.End];
    }

    private string CanonicalNumber(NumberShape shape)
    {
        var text = new StringBuilder(shape.End - shape.Start + 2);
        for (int i = shape.Start; i < shape.End; i++)
        {
            char c = _text[i];
            if (i == shape.Start + 1 && shape.Radix != 10)
            {
                text.Append(char.ToLowerInvariant(c));
            }
            else if (i == shape.ExponentAt)
            {
                if (shape.MissingFraction)
                {
                    text.Append(".0");
                }

                text.Append('e');
            }
            else if (i == shape.ExponentAt + 1 && c == '+')
            {
                continue;
            }
            else if (c != '_' || !UnderscoreIsMisplaced(i, shape))
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private sealed class NumberShape(int start, int end, int radix)
    {
        public int Start { get; } = start;

        public int End { get; set; } = end;

        public int Radix { get; } = radix;

        public bool IsFloat { get; set; }

        public int ExponentAt { get; set; } = -1;

        public bool ExponentIsUpper { get; set; }

        public bool ExponentHasPlus { get; set; }

        public bool MissingFraction { get; set; }

        public bool PrefixIsUpper { get; set; }

        public string? Problem { get; set; }

        public bool TooBig { get; set; }
    }
}
