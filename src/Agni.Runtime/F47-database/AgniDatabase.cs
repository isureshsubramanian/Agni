using System.Data.Common;
using System.Diagnostics;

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

    public RouteCommandSet? Routes { get; init; }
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

public sealed partial class AgniDatabase
{
    private const int ThreadsForSilentCalls = 80;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);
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

    public static async Task<DatabaseOpening> Open(string engine, string description)
    {
        ContainedWork.Continue();
        CancellationToken stop = ContainedWork.Token;
        try
        {
            DatabaseOpening opening = await (Volatile.Read(ref opened) is null
                ? OpenFirst(engine, description, stop)
                : OpenOnce(engine, description, stop)).ConfigureAwait(false);
            ContainedWork.Continue();
            return opening;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            ContainedWork.Continue();
            throw;
        }
    }

    private static async Task<DatabaseOpening> OpenFirst(string engine, string description, CancellationToken stop)
    {
        var driver = new CancellationTokenSource();
        using CancellationTokenRegistration forward = Forward(driver, stop);
        return await ContainedWork.Until(Task.Run(() => OpenOnce(engine, description, driver.Token), CancellationToken.None)).ConfigureAwait(false);
    }

    private static async Task<DatabaseOpening> OpenOnce(string engine, string description, CancellationToken stop)
    {
        await Opening.WaitAsync(stop).ConfigureAwait(false);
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

            using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
            clock.CancelAfter(TimeSpan.FromSeconds(30));
            (DbConnection? connection, DatabaseFailure? failure) = await ConnectForOpen(engine, address, clock.Token).ConfigureAwait(false);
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

                    if (engine != "sqlite" && !testing)
                    {
                        ReadyThreads();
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

    private static Task<(DbConnection? Connection, DatabaseFailure? Failure)> ConnectForOpen(string engine, string address, CancellationToken stop) =>
        engine == "sqlite" ? Task.Run(() => DatabaseDriver.Connect(engine, address, stop)) : DatabaseDriver.Connect(engine, address, stop);

    private static Task<bool> CheckStructure(DatabaseDriver driver, DbConnection connection, SavedDatabase saved, CancellationToken stop)
    {
        if (saved.Commands.Count == 0)
        {
            return Task.FromResult(true);
        }

        async Task<bool> Work()
        {
            using var interrupt = driver.Interrupt(connection, stop);
            foreach (SavedCommand command in saved.Commands)
            {
                (DatabaseShape? shape, DatabaseFailure? problem) = await DatabaseStructure.Describe(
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

    private static void ReadyThreads()
    {
        ThreadPool.GetMinThreads(out int workers, out int ports);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount + ThreadsForSilentCalls), ports);
    }

    private static Task<DbTransaction> BeginOuter(DatabaseDriver driver, DbConnection connection, CancellationToken stop)
    {
        async Task<DbTransaction> Work()
        {
            using var interrupt = driver.Interrupt(connection, stop);
            return await BusyDatabase.Wait(() => connection.BeginTransactionAsync(stop).AsTask(), stop).ConfigureAwait(false);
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

    public AgniDatabase Fail(string kind, string message)
    {
        binding?.Lease.MarkFailed(new(kind, message));
        return this;
    }

    public Task<DatabaseAnswer> Read(DatabaseCommand command, DatabaseValues values, long most) =>
        Run(command, values, most, reads: true, changes: false, many: false);

    public Task<DatabaseAnswer> Change(DatabaseCommand command, DatabaseValues values, long most) =>
        Run(command, values, most, reads: false, changes: true, many: false);

    public Task<DatabaseAnswer> ChangeRead(DatabaseCommand command, DatabaseValues values, long most) =>
        Run(command, values, most, reads: true, changes: true, many: false);

    public Task<DatabaseAnswer> ChangeMany(DatabaseCommand command, DatabaseValues rows, long most) =>
        Run(command, rows, most, reads: false, changes: true, many: true);

    private string Engine => session.Driver.Engine;

    private static DatabaseFailure StructureChanged() => new("StructureChanged", "The database structure changed. Run agni database check again.");

    private static DatabaseFailure NotAllowed() => new("NotAllowed", "Start a new transaction on the open database.");

    private static DatabaseAnswer Failure(DatabaseFailure failure) => new() { Failure = failure };

    private async Task<T> Timed<T>(Func<CancellationToken, Task<T>> work, Func<DatabaseFailure, T> failure, bool saving = false)
    {
        TimeSpan limit = TimeSpan.FromSeconds(seconds);
        if (binding is { } bound)
        {
            TimeSpan left = bound.Limit - Stopwatch.GetElapsedTime(bound.Started);
            limit = left < limit ? left : limit;
        }

        using var watch = CancellationTokenSource.CreateLinkedTokenSource(ContainedWork.Token);
        var driver = new CancellationTokenSource();
        T answer;
        try
        {
            using CancellationTokenRegistration forward = Forward(driver, watch.Token);
            if (limit <= TimeSpan.Zero)
            {
                watch.Cancel();
            }
            else
            {
                watch.CancelAfter(limit);
            }

            answer = await WithinGrace(Task.Run(() => work(driver.Token)), saving, watch.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            answer = failure(DatabaseErrors.From(error, watch.Token));
        }

        ContainedWork.Continue();
        return answer;
    }

    private async Task<T> WithinGrace<T>(Task<T> running, bool saving, CancellationToken stop)
    {
        try
        {
            return await running.WaitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }

        if (await EndsWithinGrace(running).ConfigureAwait(false))
        {
            return await running.ConfigureAwait(false);
        }

        DatabaseFailure late = saving ? new("SaveFailed", "Saving could not be confirmed. Check the database before retrying.")
            : new("TimeLimit", "The time limit was reached. Try again or allow more time.");
        binding?.Lease.MarkFailed(late);
        throw new DatabaseProblem(late);
    }

    private static async Task<bool> EndsWithinGrace(Task running)
    {
        await Task.WhenAny(running, Task.Delay(Grace, CancellationToken.None)).ConfigureAwait(false);
        if (running.IsCompleted)
        {
            return true;
        }

        Observe(running);
        return false;
    }

    private static CancellationTokenRegistration Forward(CancellationTokenSource driver, CancellationToken stop) =>
        stop.UnsafeRegister(static source => Observe(((CancellationTokenSource)source!).CancelAsync()), driver);

    private static void Observe(Task work) =>
        _ = work.ContinueWith(static late => _ = late.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
