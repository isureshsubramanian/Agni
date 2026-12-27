namespace Agni.Runtime;

public sealed class LibraryValues
{
    private readonly List<object?[]> _rows = [];
    private readonly List<object?> _row = [];

    public IReadOnlyList<object?[]> Rows => _rows;

    public IReadOnlyList<object?> Row => _row;

    public LibraryValues AddInt(long value) => Add(value);

    public LibraryValues AddFloat(double value) => Add(value);

    public LibraryValues AddBool(bool value) => Add(value);

    public LibraryValues AddText(string value) => Add(value);

    public LibraryValues AddNone() => Add(null);

    public LibraryValues AddInts(long[] values) => Add(values);

    public LibraryValues AddTexts(string[] values) => Add(values);

    public LibraryValues EndRow()
    {
        _rows.Add([.. _row]);
        _row.Clear();
        return this;
    }

    private LibraryValues Add(object? value)
    {
        _row.Add(value);
        return this;
    }
}
