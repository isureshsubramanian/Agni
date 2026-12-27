using System.Data.Common;
using System.Diagnostics;

namespace Agni.Runtime;

public sealed class LibraryFailure(string kind, string message)
{
    public string Kind { get; } = kind;

    public string Message { get; } = message;
}

public sealed class LibraryCommand(string written, string sent, string verb, string? insertTable, string[] insertColumns, string[] columns)
{
    public string Written { get; } = written;

    public string Sent { get; } = sent;

    public string Verb { get; } = verb;

    public string? InsertTable { get; } = insertTable;

    public IReadOnlyList<string> InsertColumns { get; } = insertColumns;

    public IReadOnlyList<string> Columns { get; } = columns;
}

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

public sealed class LibraryOpening(LibraryHandle? database, LibraryFailure? failure)
{
    public bool Failed => failure is not null;

    public string FailureKind => failure?.Kind ?? string.Empty;

    public string FailureMessage => failure?.Message ?? string.Empty;

    public LibraryHandle Database => database ?? throw new InvalidOperationException("The database was not opened.");
}

public sealed partial class AgniDatabase : LibraryHandle
{
    private static readonly SemaphoreSlim Opening = new(1);
    private static AgniDatabase? opened;
    private readonly Session session;
    private readonly Binding? binding;
    private readonly string user;
    private readonly int seconds;

    private AgniDatabase(Session session, Binding? binding = null, string user = "", int seconds = 30)
    {
        this.session = session;
        this.binding = binding;
        this.user = user;
        this.seconds = seconds;
    }

    public static bool ForTests { get; set; }

    public static async Task<LibraryOpening> Open(string engine, string description)
    {
        await Opening.WaitAsync().ConfigureAwait(false);
        try
        {
            if (opened is not null)
            {
                return (opened.session.Outer is not null) == ForTests
                    ? new(opened, null)
                    : new(null, new("NotAllowed", "Open the database in the intended mode before running commands."));
            }

            bool testing = ForTests;
            string variable = testing ? "DATABASE_TEST_URL" : "DATABASE_URL";
            string? address = Environment.GetEnvironmentVariable(variable);
            if (testing && !string.IsNullOrWhiteSpace(address) && DatabaseDriver.SameDatabase(engine, address, Environment.GetEnvironmentVariable("DATABASE_URL")))
            {
                return new(null, new("NoAddress", "DATABASE_TEST_URL names the same database as DATABASE_URL. Set it to a separate test database."));
            }

            if (string.IsNullOrWhiteSpace(address))
            {
                return new(null, new("NoAddress", testing ? "Set DATABASE_TEST_URL to a separate test database." : "Set DATABASE_URL to the database address."));
            }

            if (!SavedDatabase.TryRead(description, engine, out SavedDatabase? saved))
            {
                return new(null, StructureChanged());
            }

            using var clock = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            (DbConnection? connection, LibraryFailure? failure) = await ConnectForOpen(engine, address, clock.Token).ConfigureAwait(false);
            if (connection is null)
            {
                return new(null, failure);
            }

            bool keepConnection = false;
            try
            {
                DatabaseDriver driver = DatabaseDriver.For(engine);
                if (!await CheckStructure(driver, connection, saved, clock.Token).ConfigureAwait(false))
                {
                    return new(null, StructureChanged());
                }

                try
                {
                    string writes = driver.Address(address, readOnly: false);
                    string reads = driver.Address(address, readOnly: true);
                    DbTransaction? outer = null;
                    if (testing)
                    {
                        outer = await BeginOuter(driver, connection, clock.Token).ConfigureAwait(false);
                    }

                    opened = new(new Session(driver, writes, reads, testing ? connection : null, outer));
                    keepConnection = testing;
                    return new(opened, null);
                }
                catch (Exception error) when (DatabaseErrors.Known(error))
                {
                    return new(null, DatabaseErrors.From(error, clock.Token, opening: true));
                }
            }
            finally
            {
                if (!keepConnection)
                {
                    await DatabaseErrors.Dispose(connection).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Opening.Release();
        }
    }

    private static Task<(DbConnection? Connection, LibraryFailure? Failure)> ConnectForOpen(string engine, string address, CancellationToken stop) =>
        engine == "sqlite" ? Task.Run(() => DatabaseDriver.Connect(engine, address, stop)) : DatabaseDriver.Connect(engine, address, stop);

    private static Task<bool> CheckStructure(DatabaseDriver driver, DbConnection connection, SavedDatabase saved, CancellationToken stop)
    {
        if (saved.Commands.Count == 0)
        {
            return Task.FromResult(true);
        }

        async Task<bool> Work()
        {
            using var interrupt = driver.Interrupt(connection, 30, stop);
            foreach (SavedCommand command in saved.Commands)
            {
                (DatabaseShape? shape, LibraryFailure? problem) = await DatabaseStructure.Describe(
                    connection, driver.Engine, command.Sent, command.IsChange, command.Values.Length, alreadyChecked: true, stop).ConfigureAwait(false);
                if (problem is not null || shape is null || !command.Matches(shape))
                {
                    return false;
                }
            }

            return true;
        }

        return driver.Engine == "sqlite" ? Task.Run(Work) : Work();
    }

    private static Task<DbTransaction> BeginOuter(DatabaseDriver driver, DbConnection connection, CancellationToken stop)
    {
        async Task<DbTransaction> Work()
        {
            using var interrupt = driver.Interrupt(connection, 30, stop);
            return await connection.BeginTransactionAsync(stop).ConfigureAwait(false);
        }

        return driver.Engine == "sqlite" ? Task.Run(Work) : Work();
    }

    public static async Task EndTest()
    {
        await Opening.WaitAsync().ConfigureAwait(false);
        try
        {
            if (opened?.session.Outer is not null)
            {
                Session current = opened.session;
                opened = null;
                await current.EndTest().ConfigureAwait(false);
            }
        }
        finally
        {
            Opening.Release();
        }
    }

    public AgniDatabase ForUser(string user) => new(session, binding, user, seconds);

    public AgniDatabase WithLimit(long seconds) => new(session, binding, user, (int)Math.Clamp(seconds, 1, 3_600));

    public override AgniDatabase Choose(string name, LibraryValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return (name, values.Row) switch
        {
            ("for_user", [string user]) => ForUser(user),
            ("with_limit", [long seconds]) => WithLimit(seconds),
            _ => throw NotOffered(name),
        };
    }

    protected override Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most) => name switch
    {
        "read" or "read_one" => Read(command, values, most),
        "change" => Change(command, values, most),
        "change_read" => ChangeRead(command, values, most),
        "change_many" => ChangeMany(command, values, most),
        _ => throw NotOffered(name),
    };

    private static InvalidOperationException NotOffered(string name) => new($"The database library does not offer {name}.");

    public override AgniDatabase Fail(string kind, string message)
    {
        binding?.Lease.MarkFailed(new(kind, message));
        return this;
    }

    public Task<LibraryAnswer> Read(LibraryCommand command, LibraryValues values, long most) =>
        Run(command, values, most, reads: true, changes: false, many: false);

    public Task<LibraryAnswer> Change(LibraryCommand command, LibraryValues values, long most) =>
        Run(command, values, most, reads: false, changes: true, many: false);

    public Task<LibraryAnswer> ChangeRead(LibraryCommand command, LibraryValues values, long most) =>
        Run(command, values, most, reads: true, changes: true, many: false);

    public Task<LibraryAnswer> ChangeMany(LibraryCommand command, LibraryValues rows, long most) =>
        Run(command, rows, most, reads: false, changes: true, many: true);

    private string Engine => session.Driver.Engine;

    private static LibraryFailure StructureChanged() => new("StructureChanged", "The database structure changed. Run agni database check again.");

    private static LibraryFailure NotAllowed() => new("NotAllowed", "Start a new transaction on the open database.");

    private static LibraryAnswer Failure(LibraryFailure failure) => new() { Failure = failure };

    private async Task<T> Timed<T>(Func<CancellationToken, Task<T>> work, Func<LibraryFailure, T> failure)
    {
        TimeSpan limit = TimeSpan.FromSeconds(seconds);
        if (binding is { } bound)
        {
            TimeSpan left = bound.Limit - Stopwatch.GetElapsedTime(bound.Started);
            limit = left < limit ? left : limit;
        }

        using var clock = new CancellationTokenSource();
        if (limit <= TimeSpan.Zero)
        {
            clock.Cancel();
        }
        else
        {
            clock.CancelAfter(limit);
        }

        try
        {
            return Engine == "sqlite" ? await Task.Run(() => work(clock.Token)).ConfigureAwait(false) : await work(clock.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            return failure(DatabaseErrors.From(error, clock.Token));
        }
    }
}
