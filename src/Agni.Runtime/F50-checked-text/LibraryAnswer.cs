namespace Agni.Runtime;

public sealed class LibraryAnswer
{
    public LibraryFailure? Failure { get; init; }

    public bool Failed => Failure is not null;

    public long Changed { get; init; }

    public IReadOnlyList<object?[]> Rows { get; init; } = [];

    public long Count => Rows.Count;

    public string FailureKind => Failure?.Kind ?? string.Empty;

    public string FailureMessage => Failure?.Message ?? string.Empty;

    public bool NoneAt(long row, long field) => Rows[(int)row][field] is null;

    public long IntAt(long row, long field) => (long)Rows[(int)row][field]!;

    public double FloatAt(long row, long field) => (double)Rows[(int)row][field]!;

    public bool BoolAt(long row, long field) => (bool)Rows[(int)row][field]!;

    public string TextAt(long row, long field) => (string)Rows[(int)row][field]!;
}
