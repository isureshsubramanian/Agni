using System.Data.Common;
using System.Diagnostics;
using Agni.Observability;
using Agni.Runtime;

namespace Agni.Sql;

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

    public static async Task<LibraryOpening> Open(SqlEngine engine, string description, bool testing, CancellationToken cancellationToken)
    {
        await Opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (opened is not null)
            {
                return ReferenceEquals(opened.Engine, engine) && (opened.session.Outer is not null) == testing
                    ? new(opened, null)
                    : new(null, new("NotAllowed", "Open the database in the intended mode before running commands."));
            }

            string variable = testing ? "DATABASE_TEST_URL" : "DATABASE_URL";
            string? address = Environment.GetEnvironmentVariable(variable);
            if (testing && !string.IsNullOrWhiteSpace(address) && engine.SameDatabase(address, Environment.GetEnvironmentVariable("DATABASE_URL")))
            {
                return new(null, new("NoAddress", "DATABASE_TEST_URL names the same database as DATABASE_URL. Set it to a separate test database."));
            }

            if (string.IsNullOrWhiteSpace(address))
            {
                return new(null, new("NoAddress", testing ? "Set DATABASE_TEST_URL to a separate test database." : "Set DATABASE_URL to the database address."));
            }

            if (!SavedDatabase.TryRead(description, engine.Kind, out SavedDatabase? saved))
            {
                return new(null, StructureChanged());
            }

            using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            clock.CancelAfter(TimeSpan.FromSeconds(30));
            (DbConnection? connection, LibraryFailure? failure) = await engine.Run(stop => DatabaseDriver.Connect(engine, address, stop), clock.Token).ConfigureAwait(false);
            if (connection is null)
            {
                return new(null, failure);
            }

            bool keepConnection = false;
            try
            {
                DatabaseDriver driver = DatabaseDriver.For(engine);
                if (testing && !await IsTestDatabase(driver, connection, clock.Token).ConfigureAwait(false))
                {
                    return new(null, new("NoAddress", "The database in DATABASE_TEST_URL has no table agni_test_database, so Agni runs no test in it. If it really is a test database, a person marks it once with: create table agni_test_database (id int). Never do this in a real database."
                        + (engine.Kind == "sqlserver" ? " The account of the tests also needs the right to select from this table." : "")));
                }

                if (!await CheckStructure(driver, connection, saved, clock.Token).ConfigureAwait(false))
                {
                    return new(null, StructureChanged());
                }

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
                return new(null, DatabaseErrors.From(engine, error, clock.Token, opening: true));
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

    private static Task<bool> CheckStructure(DatabaseDriver driver, DbConnection connection, SavedDatabase saved, CancellationToken stop)
    {
        if (saved.Commands.Count == 0)
        {
            return Task.FromResult(true);
        }

        async Task<bool> Work(CancellationToken cancellationToken)
        {
            using var interrupt = driver.Interrupt(connection, 30, cancellationToken);
            foreach (SavedCommand command in saved.Commands)
            {
                (DatabaseShape? shape, LibraryFailure? problem) = await DatabaseStructure.Describe(
                    connection, driver.Engine, command.Sent, command.IsChange, command.Values.Length, alreadyChecked: true, cancellationToken).ConfigureAwait(false);
                if (problem is not null || shape is null || !command.Matches(shape))
                {
                    return false;
                }
            }

            return true;
        }

        return driver.Engine.Run(Work, stop);
    }

    private static Task<bool> IsTestDatabase(DatabaseDriver driver, DbConnection connection, CancellationToken stop)
    {
        async Task<bool> Work(CancellationToken cancellationToken)
        {
            using var interrupt = driver.Interrupt(connection, 30, cancellationToken);
            return await driver.Engine.IsTestDatabase(connection, cancellationToken).ConfigureAwait(false);
        }

        return driver.Engine.Run(Work, stop);
    }

    private static Task<DbTransaction> BeginOuter(DatabaseDriver driver, DbConnection connection, CancellationToken stop)
    {
        async Task<DbTransaction> Work(CancellationToken cancellationToken)
        {
            using var interrupt = driver.Interrupt(connection, 30, cancellationToken);
            return await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        }

        return driver.Engine.Run(Work, stop);
    }

    public static async Task EndTest(CancellationToken cancellationToken)
    {
        await Opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (opened?.session.Outer is not null)
            {
                Session current = opened.session;
                opened = null;
                await current.EndTest(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Opening.Release();
        }
    }

    public override Task EndTestAsync(CancellationToken cancellationToken) => EndTest(cancellationToken);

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

    private SqlEngine Engine => session.Driver.Engine;

    private static LibraryFailure StructureChanged() => new("StructureChanged", "The database structure changed. Run agni database check again.");

    private static LibraryFailure NotAllowed() => new("NotAllowed", "Start a new transaction on the open database.");

    private static LibraryAnswer Failure(LibraryFailure failure) => new() { Failure = failure };

    private async Task<T> Timed<T>(Func<CancellationToken, Task<T>> work, Func<LibraryFailure, T> failure)
    {
        using var measurement = Signals.DatabaseWork?.Begin();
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

        T result;
        try
        {
            result = await Engine.Run(work, clock.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            result = failure(DatabaseErrors.From(Engine, error, clock.Token));
        }

        measurement?.Finish(result switch
        {
            LibraryAnswer answer => Outcome(answer.FailureKind),
            LibraryOpening opening => Outcome(opening.FailureKind),
            _ => OperationOutcome.Failed,
        });
        return result;
    }

    private static OperationOutcome Outcome(string kind) => kind switch
    {
        "" => OperationOutcome.Completed,
        "Refused" or "NotAllowed" => OperationOutcome.Refused,
        _ => OperationOutcome.Failed,
    };
}
