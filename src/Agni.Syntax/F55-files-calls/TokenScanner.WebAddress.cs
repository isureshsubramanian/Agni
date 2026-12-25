namespace Agni.Syntax;

internal sealed partial class TokenScanner
{
    private void ScanWebAddress(int start)
    {
        ScanTextSegment(continuesText: false, start);
        _marks |= TokenMarks.WebAddress;
    }
}
