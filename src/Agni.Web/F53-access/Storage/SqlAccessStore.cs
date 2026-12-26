using System.Data.Common;
using System.Security.Cryptography;
using Agni.Runtime;

namespace Agni.Web.Access;

public sealed class SqlAccessStore : IAccessStore, IAsyncDisposable
{
    public static readonly TimeSpan RevocationDelay = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(8);
    private const int Attempts = 5;
    private static readonly TimeSpan s_shortestCheck = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_timerTolerance = TimeSpan.FromMilliseconds(100);
    private const int WatchPortion = 100;
    private readonly AccessDialect _dialect;
    private readonly Func<CancellationToken, Task<DbConnection>> _open;
    private readonly TimeProvider _clock;
    private readonly SessionWatches _watches = new();
    private readonly SemaphoreSlim? _oneAtATime;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _watching;
    private readonly bool _background;
    private Task _cleaning = Task.CompletedTask;
    private long _confirmed;
    private long _nextCleanup;
    private int _cleanupRunning;
    private long _backgroundFailures;
    private long _retries;
    private int _disposed;

    private SqlAccessStore(AccessDialect dialect, Func<CancellationToken, Task<DbConnection>> open, TimeProvider clock, bool background, bool oneAtATime)
    {
        _dialect = dialect;
        _open = open;
        _clock = clock;
        _oneAtATime = oneAtATime ? new SemaphoreSlim(1) : null;
        _background = background;
        _confirmed = clock.GetTimestamp();
        _watching = background ? Task.Run(WatchAsync) : Task.CompletedTask;
    }

    public AccessDatabase Database => _dialect.Database;

    public long BackgroundFailures => Interlocked.Read(ref _backgroundFailures);

    public long Retries => Interlocked.Read(ref _retries);

    public static Task<SqlAccessStore> OpenAsync(AccessDatabase database, string address, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        AccessDialect dialect = AccessDialect.For(database);
        return StartAsync(dialect, token => ConnectAsync(dialect, address, token), clock, background: true, cancellationToken,
            oneAtATime: database == AccessDatabase.Sqlite);
    }

    public static async Task CheckTablesAsync(AccessDatabase database, string address, CancellationToken cancellationToken)
    {
        AccessDialect dialect = AccessDialect.For(database);
        DbConnection connection = await ConnectAsync(dialect, address, cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            await AccessTableCheck.RunAsync(dialect, connection, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<bool> FitsKeyAsync(AccessDatabase database, string address, string key, CancellationToken cancellationToken)
    {
        AccessDialect dialect = AccessDialect.For(database);
        var store = new SqlAccessStore(dialect, token => ConnectAsync(dialect, address, token), TimeProvider.System, background: false, oneAtATime: false);
        await using (store.ConfigureAwait(false))
        {
            return await new AccessLogin(store, TimeProvider.System, Convert.FromHexString(key)).FitsItsKeyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public static Task<SqlAccessStore> OpenAsync(AccessDatabase database, DbProviderFactory factory, string connectionText,
        TimeProvider clock, CancellationToken cancellationToken) =>
        OpenAsync(database, factory, connectionText, clock, background: true, cancellationToken);

    internal static Task<SqlAccessStore> OpenAsync(AccessDatabase database, DbProviderFactory factory, string connectionText,
        TimeProvider clock, bool background, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return StartAsync(AccessDialect.For(database), token => OpenWithAsync(factory, connectionText, token), clock, background, cancellationToken);
    }

    async ValueTask<TResult> IAccessStore.ExecuteAsync<TResult>(TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return await AttemptAsync(clock, operation, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _oneAtATime?.Release();
                }
            }
            catch (DbException error) when (attempt < Attempts && _dialect.IsRetryable(error) && !cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _retries);
            }
            catch (DbException error) when (_dialect.QuotesValues(error))
            {
                throw new AccessStorageException("The login step met the same conflict in the database too many times. Try again.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(5, 30) * attempt), _clock, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<CleanupResult> CleanUpAsync(CancellationToken cancellationToken)
    {
        await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DbConnection connection = await _open(cancellationToken).ConfigureAwait(false);
            try
            {
                return await AccessCleanup.RunAsync(_dialect, connection, AccessTime.Now(_clock), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _oneAtATime?.Release();
        }
    }

    internal async Task CheckWatchedSessionsAsync(CancellationToken cancellationToken)
    {
        string[] watched = _watches.Watched();
        if (watched.Length == 0)
            return;

        DbConnection connection = await _open(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (string[] portion in watched.Chunk(WatchPortion))
            {
                var command = new AccessCommand(_dialect);
                string moment = command.Time(AccessTime.Now(_clock));
                string list = string.Join(", ", portion.Select(command.Text));
                string text = $"SELECT s.session_hash FROM agni_sessions s WHERE s.expires_at > {moment} AND s.session_hash IN ({list})";
                List<string> alive = await AccessQueries.ReadAsync(command, connection, null, text,
                    reader => AccessColumns.Text(reader, 0), cancellationToken).ConfigureAwait(false);
                _watches.EndAll(portion.Except(alive, StringComparer.Ordinal));
            }
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task ConfirmWatchedSessionsAsync(CancellationToken cancellationToken)
    {
        long started = _clock.GetTimestamp();
        TimeSpan left = SilenceLimit - _clock.GetElapsedTime(_confirmed, started);
        try
        {
            await CheckWithinAsync(left > s_shortestCheck ? left : s_shortestCheck, cancellationToken).ConfigureAwait(false);
            _confirmed = started;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _backgroundFailures);
            if (_clock.GetElapsedTime(_confirmed) < SilenceLimit - s_timerTolerance)
                return;

            _watches.EndAll(_watches.Watched());
            _confirmed = _clock.GetTimestamp();
        }
    }

    private async Task CheckWithinAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        var abandoned = new CancellationTokenSource();
        try
        {
            await Task.Run(() => CheckWatchedSessionsAsync(abandoned.Token), CancellationToken.None)
                .WaitAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            AccessCancellation.Signal(abandoned);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _stopping.CancelAsync().ConfigureAwait(false);
        await _watching.ConfigureAwait(false);
        await Volatile.Read(ref _cleaning).ConfigureAwait(false);
        _stopping.Dispose();
    }

    private Task WaitForTurnAsync(CancellationToken cancellationToken) => _oneAtATime?.WaitAsync(cancellationToken) ?? Task.CompletedTask;

    private async ValueTask<TResult> AttemptAsync<TResult>(TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken)
    {
        DbConnection connection = await _open(cancellationToken).ConfigureAwait(false);
        try
        {
            DbTransaction transaction = await connection.BeginTransactionAsync(_dialect.Isolation, cancellationToken).ConfigureAwait(false);
            try
            {
                DateTimeOffset now = AccessTime.Now(clock);
                var work = new SqlAccessTransaction(_dialect, connection, transaction, now, _watches);
                TResult result = await operation(work, now, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                _watches.EndAll(work.EndedSessions);
                ScheduleCleanup(now);
                return result;
            }
            finally
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ScheduleCleanup(DateTimeOffset now)
    {
        if (!_background || AccessTime.Stored(now) < Interlocked.Read(ref _nextCleanup) || Volatile.Read(ref _disposed) != 0 ||
            Interlocked.CompareExchange(ref _cleanupRunning, 1, 0) != 0)
            return;

        Interlocked.Exchange(ref _nextCleanup, AccessTime.Stored(now + CleanupInterval));
        Volatile.Write(ref _cleaning, Task.Run(CleanInBackgroundAsync));
    }

    private async Task CleanInBackgroundAsync()
    {
        try
        {
            CleanupResult result = await CleanUpAsync(_stopping.Token).ConfigureAwait(false);
            if (result.MoreWaiting)
                Interlocked.Exchange(ref _nextCleanup, 0);
        }
        catch (Exception error) when (error is not OperationCanceledException || !_stopping.IsCancellationRequested)
        {
            Interlocked.Increment(ref _backgroundFailures);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Volatile.Write(ref _cleanupRunning, 0);
        }
    }

    private async Task WatchAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RevocationDelay, _clock, _stopping.Token).ConfigureAwait(false);
                await ConfirmWatchedSessionsAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stopping.IsCancellationRequested)
            {
            }
        }
    }

    private static async Task<SqlAccessStore> StartAsync(AccessDialect dialect, Func<CancellationToken, Task<DbConnection>> open,
        TimeProvider clock, bool background, CancellationToken cancellationToken, bool oneAtATime = false)
    {
        ArgumentNullException.ThrowIfNull(clock);
        DbConnection connection = await open(cancellationToken).ConfigureAwait(false);
        try
        {
            await AccessTableCheck.RunAsync(dialect, connection, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        return new SqlAccessStore(dialect, open, clock, background, oneAtATime);
    }

    private static async Task<DbConnection> ConnectAsync(AccessDialect dialect, string address, CancellationToken cancellationToken)
    {
        var (connection, failure) = await DatabaseDriver.Connect(dialect.Engine, address, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is null)
        {
            throw new AccessStorageException(failure?.Message ?? "The database could not be opened.");
        }

        if (dialect.Database == AccessDatabase.Sqlite)
        {
            await WaitInSmallStepsAsync(connection, cancellationToken).ConfigureAwait(false);
        }

        return connection;
    }

    private static async Task WaitInSmallStepsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            DbCommand command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "PRAGMA busy_timeout = 1000";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void SetText(DbConnection connection, string connectionText)
    {
        try
        {
            connection.ConnectionString = connectionText;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or NotSupportedException)
        {
            throw new AccessStorageException("The database driver does not accept the connection text. Check its names and values.");
        }
    }

    private static async Task<DbConnection> OpenWithAsync(DbProviderFactory factory, string connectionText, CancellationToken cancellationToken)
    {
        DbConnection connection = factory.CreateConnection() ?? throw new AccessStorageException("The database driver made no connection.");
        try
        {
            SetText(connection, connectionText);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
