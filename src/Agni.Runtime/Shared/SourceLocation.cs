namespace Agni.Runtime;

public readonly record struct SourceLocation(string File, int Line, int Column)
{
    public override string ToString() => File + ":" + Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ":" + Column.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
