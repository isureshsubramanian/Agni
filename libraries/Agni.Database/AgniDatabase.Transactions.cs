using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Agni.Runtime;

namespace Agni.Database;

public sealed partial class AgniDatabase
{
    private Task<LibraryAnswer> Run(LibraryCommand command, LibraryValues values, long most, bool reads, bool changes, bool many)
    {
        return Timed(async stop =>
        {
            if (binding is { } bound)
            {
                if (bound.Lease.Closed || session.Ended)
                {
                    return Failure(NotAllowed());
                }

                try
                {
                    await bound.Lease.Gate.WaitAsync(stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException error)
                {
                    LibraryFailure failure = DatabaseErrors.From(error, stop);
                    bound.Lease.MarkFailed(failure);
                    return Failure(failure);
                }

                try
                {
                    return await Step(bound.Lease, command, values, most, reads, changes, many, stop).ConfigureAwait(false);
                }
                finally
                {
                    bound.Lease.Gate.Release();
                    GC.KeepAlive(bound);
                }
            }

            if (session.Ended)
            {
                return Failure(NotAllowed());
            }

            if (!changes && session.Outer is null)
            {
                return await ReadAlone(command, values, most, stop).ConfigureAwait(false);
            }

            Lease lease = await Take(changes ? "agni_work" : "agni_read", stop).ConfigureAwait(false);
            await lease.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                LibraryAnswer result = await Step(lease, command, values, most, reads, changes, many, stop).ConfigureAwait(false);
                if (result.Failed)
                {
                    return result;
                }

                LibraryAnswer saved = await lease.Finish(save: true, stop).ConfigureAwait(false);
                return saved.Failed ? saved : result;
            }
            finally
            {
                try
                {
                    if (!lease.Closed)
                    {
                        await lease.Finish(save: false, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    lease.Gate.Release();
                }
            }
        }, Failure);
    }

    private async Task<LibraryAnswer> ReadAlone(LibraryCommand command, LibraryValues values, long most, CancellationToken stop)
    {
        await session.Readers.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            await using DbConnection connection = await ConnectWork(session.ReadAddress, stop).ConfigureAwait(false);
            using var interrupt = session.Driver.Interrupt(connection, seconds, stop);
            return await Execute(connection, null, command, values, most, reads: true, changes: false, many: false, stop).ConfigureAwait(false);
        }
        finally
        {
            session.Readers.Release();
        }
    }

    public override bool InBlock => binding is not null;

    public override Task<LibraryOpening> Begin() => Timed(async stop =>
    {
        if (binding is not null || session.Ended)
        {
            return new LibraryOpening(null, NotAllowed());
        }

        long started = Stopwatch.GetTimestamp();
        Lease lease = await Take("agni_work", stop).ConfigureAwait(false);
        return new LibraryOpening(new AgniDatabase(session, new Binding(lease, started, TimeSpan.FromSeconds(seconds)), user, seconds), null);
    }, static failure => new LibraryOpening(null, failure));

    public override Task<LibraryAnswer> Save() => FinishBound(save: true);

    public override Task<LibraryAnswer> Undo() => FinishBound(save: false);

    private Task<LibraryAnswer> FinishBound(bool save) => Timed(async stop =>
    {
        if (binding is not { } bound)
        {
            return Failure(NotAllowed());
        }

        await bound.Lease.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (bound.Lease.Closed || session.Ended)
            {
                return Failure(NotAllowed());
            }

            return await bound.Lease.Finish(save, stop).ConfigureAwait(false);
        }
        finally
        {
            bound.Lease.Gate.Release();
            GC.KeepAlive(bound);
        }
    }, Failure);

    private async Task<DbConnection> ConnectWork(string address, CancellationToken stop)
    {
        try
        {
            return await session.Driver.OpenConnection(address, stop).ConfigureAwait(false);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            throw new DatabaseProblem(DatabaseErrors.From(error, stop, opening: true));
        }
    }

    private async Task<Lease> Take(string mark, CancellationToken stop)
    {
        DatabaseTurns? turns = session.Turns;
        if (turns is not null)
        {
            await turns.Enter(stop).ConfigureAwait(false);
        }
        else
        {
            await session.Writers.WaitAsync(stop).ConfigureAwait(false);
        }

        DbConnection? connection = null;
        bool taken = false;
        try
        {
            if (session.Ended)
            {
                throw new DatabaseProblem(NotAllowed());
            }

            connection = session.TestConnection ?? await ConnectWork(session.WriteAddress, stop).ConfigureAwait(false);
            using var interrupt = session.Driver.Interrupt(connection, seconds, stop);
            DbTransaction transaction;
            if (session.Outer is { } outer)
            {
                await outer.SaveAsync(mark, stop).ConfigureAwait(false);
                transaction = outer;
            }
            else
            {
                transaction = await connection.BeginTransactionAsync(stop).ConfigureAwait(false);
            }

            Lease lease = new(session, connection, transaction, mark, seconds);
            session.SetTestLease(lease);
            taken = true;
            return lease;
        }
        finally
        {
            if (!taken)
            {
                if (connection is not null && session.Outer is null)
                {
                    await DatabaseErrors.Dispose(connection).ConfigureAwait(false);
                }

                session.ReleaseWriter();
            }
        }
    }

    private async Task<LibraryAnswer> Step(Lease lease, LibraryCommand command, LibraryValues values, long most, bool reads, bool changes, bool many, CancellationToken stop)
    {
        if (lease.Closed || session.Ended)
        {
            return Failure(NotAllowed());
        }

        if (lease.Failed is { } failed)
        {
            return Failure(failed);
        }

        LibraryAnswer answer;
        try
        {
            using var interrupt = session.Driver.Interrupt(lease.Connection, seconds, stop);
            bool guarded = !changes && Engine == "postgresql";
            if (guarded)
            {
                await Send(lease, "savepoint agni_look; set local transaction_read_only = on", stop).ConfigureAwait(false);
            }

            answer = await Execute(lease.Connection, lease.Transaction, command, values, most, reads, changes, many, stop).ConfigureAwait(false);
            if (guarded)
            {
                await Send(lease, "rollback to savepoint agni_look; release savepoint agni_look", stop).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            LibraryFailure failure = DatabaseErrors.From(error, stop);
            if (failure.Kind == "Other" && lease.Connection.State is ConnectionState.Closed or ConnectionState.Broken)
            {
                failure = new("ConnectionLost", "The database connection was lost. Reconnect and try again.");
            }

            answer = Failure(failure);
        }

        if (answer.Failure is { } failedCommand)
        {
            lease.MarkFailed(failedCommand);
        }

        return answer;
    }

    private async Task Send(Lease lease, string text, CancellationToken stop)
    {
        await using DbCommand command = Prepare(lease.Connection, lease.Transaction, text);
        await command.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
    }

    private sealed class Session(DatabaseDriver driver, string writeAddress, string readAddress, DbConnection? testConnection, DbTransaction? outer)
    {
        private readonly Lock testLock = new();
        private Lease? testLease;
        private volatile bool ended;

        internal DatabaseDriver Driver { get; } = driver;
        internal string WriteAddress { get; } = writeAddress;
        internal string ReadAddress { get; } = readAddress;
        internal DbConnection? TestConnection { get; } = testConnection;
        internal DbTransaction? Outer { get; } = outer;
        internal SemaphoreSlim Readers { get; } = new(20);
        internal SemaphoreSlim Writers { get; } = new(20);
        internal DatabaseTurns? Turns { get; } = driver.Engine == "sqlite" || outer is not null ? new() : null;
        internal bool Ended => ended;

        internal void SetTestLease(Lease lease)
        {
            if (Outer is null)
            {
                return;
            }

            lock (testLock)
            {
                if (ended)
                {
                    throw new DatabaseProblem(NotAllowed());
                }

                testLease = lease;
            }
        }

        internal void ReleaseWriter()
        {
            if (Outer is not null)
            {
                lock (testLock)
                {
                    testLease = null;
                }
            }

            if (Turns is not null)
            {
                Turns.Leave();
            }
            else
            {
                Writers.Release();
            }
        }

        internal async Task EndTest(CancellationToken cancellationToken)
        {
            Lease? active;
            lock (testLock)
            {
                ended = true;
                active = testLease;
            }

            if (active is not null)
            {
                await active.Abandon(cancellationToken).ConfigureAwait(false);
            }

            await Turns!.Enter(cancellationToken).ConfigureAwait(false);
            try
            {
                try
                {
                    await Outer!.RollbackAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (DatabaseErrors.Known(error))
                {
                }
                finally
                {
                    await DatabaseErrors.Dispose(Outer!).ConfigureAwait(false);
                    await DatabaseErrors.Dispose(TestConnection!).ConfigureAwait(false);
                }
            }
            finally
            {
                Turns.Leave();
            }
        }
    }

    private sealed class Binding(Lease lease, long started, TimeSpan limit)
    {
        internal Lease Lease { get; } = lease;
        internal long Started { get; } = started;
        internal TimeSpan Limit { get; } = limit;

        ~Binding()
        {
            if (!Lease.Closed)
            {
                ThreadPool.UnsafeQueueUserWorkItem(static async owned => await owned.Abandon(CancellationToken.None).ConfigureAwait(false), Lease, preferLocal: false);
            }
        }
    }

    private sealed class Lease(Session session, DbConnection connection, DbTransaction transaction, string mark, int seconds)
    {
        private volatile bool closed;
        private LibraryFailure? failed;
        internal DbConnection Connection { get; } = connection;
        internal DbTransaction Transaction { get; } = transaction;
        internal SemaphoreSlim Gate { get; } = new(1);
        internal LibraryFailure? Failed => Volatile.Read(ref failed);
        internal bool Closed => closed;

        internal void MarkFailed(LibraryFailure failure) => Interlocked.CompareExchange(ref failed, failure, null);

        internal async Task Abandon(CancellationToken cancellationToken)
        {
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Finish(save: false, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        }

        internal async Task<LibraryAnswer> Finish(bool save, CancellationToken stop)
        {
            if (closed)
            {
                return Failure(NotAllowed());
            }

            closed = true;
            bool commit = save && Failed is null;
            try
            {
                if (commit)
                {
                    using var interrupt = session.Driver.Interrupt(Connection, seconds, stop);
                    stop.ThrowIfCancellationRequested();
                    if (session.Outer is null)
                    {
                        await Transaction.CommitAsync(stop).ConfigureAwait(false);
                    }
                    else if (session.Driver.Engine != "sqlserver")
                    {
                        await Transaction.ReleaseAsync(mark, stop).ConfigureAwait(false);
                    }
                }
                else
                {
                    await Rollback(CancellationToken.None).ConfigureAwait(false);
                }

                return save && Failed is { } failure ? Failure(failure) : new();
            }
            catch (Exception error) when (DatabaseErrors.Known(error))
            {
                LibraryFailure failure = DatabaseErrors.From(error, stop);
                if (!commit)
                {
                    return Failure(Failed ?? failure);
                }

                try
                {
                    await Rollback(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception rollbackError) when (DatabaseErrors.Known(rollbackError))
                {
                }

                return Failure(failure.Kind == "Refused" ? failure : new("SaveFailed", "Saving could not be confirmed. Check the database before retrying."));
            }
            finally
            {
                if (session.Outer is null)
                {
                    await DatabaseErrors.Dispose(Transaction).ConfigureAwait(false);
                    await DatabaseErrors.Dispose(Connection).ConfigureAwait(false);
                }

                session.ReleaseWriter();
            }
        }

        private async Task Rollback(CancellationToken cancellationToken)
        {
            if (session.Outer is null)
            {
                await Transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Transaction.RollbackAsync(mark, cancellationToken).ConfigureAwait(false);
                if (session.Driver.Engine != "sqlserver")
                {
                    await Transaction.ReleaseAsync(mark, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
