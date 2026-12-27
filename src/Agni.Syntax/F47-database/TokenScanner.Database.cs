using Agni.Diagnostics;
using TextBoundary = Agni.Runtime.TextBoundary;

namespace Agni.Syntax;

internal sealed partial class TokenScanner
{
    private void ScanCheckedText()
    {
        int quote = _pos;
        _pos++;
        _textValue.Clear();
        _kind = TokenKind.CheckedTextLiteral;
        while (!AtLineEnd(_pos))
        {
            char c = _text[_pos];
            if (c == '"')
            {
                _pos++;
                _decodedText = TextBoundary.RepairText(_textValue.ToString());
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

        _marks |= TokenMarks.Malformed;
        _decodedText = TextBoundary.RepairText(_textValue.ToString());
        if (_holes.Count == 0)
        {
            Report(
                DiagnosticCodes.TextNotClosed,
                TextSpan.FromBounds(quote, _pos),
                "This database command has no closing double quote before the end of the line.",
                Fix("Add the closing double quote", new TextSpan(_pos, 0), "\"", machineSafe: true));
        }
    }
}
