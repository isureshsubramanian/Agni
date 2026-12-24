namespace Agni.Runtime;

public sealed class DatabaseFailure(string kind, string message)
{
    public string Kind { get; } = kind;

    public string Message { get; } = message;
}

public sealed class DatabaseCommand(string written, string sent, string verb, string? insertTable, string[] insertColumns, string[] columns)
{
    public string Written { get; } = written;

    public string Sent { get; } = sent;

    public string Verb { get; } = verb;

    public string? InsertTable { get; } = insertTable;

    public IReadOnlyList<string> InsertColumns { get; } = insertColumns;

    public IReadOnlyList<string> Columns { get; } = columns;
}

public sealed class DatabaseValues
{
    private readonly List<object?[]> _rows = [];
    private readonly List<object?> _row = [];

    public IReadOnlyList<object?[]> Rows => _rows;

    public IReadOnlyList<object?> Row => _row;

    public DatabaseValues AddInt(long value) => Add(value);

    public DatabaseValues AddFloat(double value) => Add(value);

    public DatabaseValues AddBool(bool value) => Add(value);

    public DatabaseValues AddText(string value) => Add(value);

    public DatabaseValues AddNone() => Add(null);

    public DatabaseValues AddInts(long[] values) => Add(values);

    public DatabaseValues AddTexts(string[] values) => Add(values);

    public DatabaseValues EndRow()
    {
        _rows.Add([.. _row]);
        _row.Clear();
        return this;
    }

    private DatabaseValues Add(object? value)
    {
        _row.Add(value);
        return this;
    }
}

public sealed class DatabaseAnswer
{
    public DatabaseFailure? Failure { get; init; }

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

public sealed class DatabaseOpening(AgniDatabase? database, DatabaseFailure? failure)
{
    public bool Failed => failure is not null;

    public string FailureKind => failure?.Kind ?? string.Empty;

    public string FailureMessage => failure?.Message ?? string.Empty;

    public AgniDatabase Database => database ?? throw new InvalidOperationException("The database was not opened.");
}

public sealed class AgniDatabase
{
    public static bool ForTests { get; set; }

    public static Task<DatabaseOpening> Open(string engine, string description) => throw new NotSupportedException();

    public static Task EndTest() => throw new NotSupportedException();

    public AgniDatabase ForUser(string user) => throw new NotSupportedException();

    public AgniDatabase WithLimit(long seconds) => throw new NotSupportedException();

    public Task<DatabaseAnswer> Read(DatabaseCommand command, DatabaseValues values, long most) => throw new NotSupportedException();

    public Task<DatabaseAnswer> Change(DatabaseCommand command, DatabaseValues values, long most) => throw new NotSupportedException();

    public Task<DatabaseAnswer> ChangeRead(DatabaseCommand command, DatabaseValues values, long most) => throw new NotSupportedException();

    public Task<DatabaseAnswer> ChangeMany(DatabaseCommand command, DatabaseValues rows, long most) => throw new NotSupportedException();

    public Task<DatabaseOpening> Begin() => throw new NotSupportedException();

    public Task<DatabaseAnswer> Save() => throw new NotSupportedException();

    public Task<DatabaseAnswer> Undo() => throw new NotSupportedException();
}
