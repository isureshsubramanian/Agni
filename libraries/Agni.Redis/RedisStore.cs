using System.Text;
using Agni.Runtime;

namespace Agni.Redis;

public sealed class RedisStore : LibraryHandle, IDisposable
{
    internal const int PoolSize = 4;
    private const int MaxKeyBytes = 512;
    private const long MaxSeconds = 31_536_000;
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    private readonly Func<CancellationToken, ValueTask<RedisConnection>> _connect;
    private readonly RedisAddress _address;
    private readonly SemaphoreSlim _slots = new(PoolSize, PoolSize);
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationToken _closedToken;
    private readonly TimeSpan _commandLimit;
    private readonly TimeSpan _waitLimit;
    private readonly TimeSpan _idleLimit;
    private readonly Lock _poolLock = new();
    private readonly Dictionary<RedisConnection.Idle, Timer> _idle = [];
    private CancellationTokenRegistration _interrupted;
    private bool _disposed;

    private RedisStore(RedisAddress address, Func<CancellationToken, ValueTask<Stream>>? connect,
        TimeSpan? commandLimit, TimeSpan? waitLimit, TimeSpan? idleLimit)
    {
        _address = address;
        _connect = connect is null ? address.ConnectAsync
            : async cancellationToken => new RedisConnection(await connect(cancellationToken).ConfigureAwait(false));
        _closedToken = _closed.Token;
        _commandLimit = commandLimit ?? CommandLimit;
        _waitLimit = waitLimit ?? WaitLimit;
        _idleLimit = idleLimit ?? IdleLimit;
    }

    internal static async Task<LibraryOpening> OpenAsync(
        string? address, CancellationToken cancellationToken,
        Func<CancellationToken, ValueTask<Stream>>? connect = null, TimeSpan? commandLimit = null, TimeSpan? waitLimit = null,
        TimeSpan? idleLimit = null)
    {
        if (LibraryTests.IsActive)
        {
            return new LibraryOpening(null, new LibraryFailure("NotAllowed", "Redis cannot open a live connection inside an Agni test."));
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Interrupt.Token);
        RedisStore? store = null;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            store = new RedisStore(RedisAddress.Parse(address), connect, commandLimit, waitLimit, idleLimit);
            RedisConnection probe = await store.ConnectAsync(stop.Token).ConfigureAwait(false);
            store.ReturnOrClose(probe, stop.Token);
            return new LibraryOpening(store, null);
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            store?.Dispose();
            await LeaveCancellationAsync(stop.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new LibraryOpening(null, RedisProblem.From(error, stop.Token, opening: true));
        }
    }

    public Task<LibraryAnswer> Get(string name, CancellationToken cancellationToken) =>
        UseAsync(new Request(Operation.Get, name), cancellationToken);

    public Task<LibraryAnswer> Set(string name, string value, long seconds, CancellationToken cancellationToken) =>
        UseAsync(new Request(Operation.Set, name, Value: value, Seconds: seconds), cancellationToken);

    public Task<LibraryAnswer> Add(string name, long increment, long seconds, CancellationToken cancellationToken) =>
        UseAsync(new Request(Operation.Add, name, Increment: increment, Seconds: seconds), cancellationToken);

    public Task<LibraryAnswer> Remove(string name, CancellationToken cancellationToken) =>
        UseAsync(new Request(Operation.Remove, name), cancellationToken);

    public override Task<LibraryOpening> Begin() => Task.FromResult(new LibraryOpening(null, RedisProblem.NotAllowed().Failure));

    public override Task<LibraryAnswer> Save() => Rejected();

    public override Task<LibraryAnswer> Undo() => Rejected();

    public override LibraryHandle Choose(string name, LibraryValues values) =>
        throw new InvalidOperationException("Redis does not offer handle selection.");

    protected override Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most) =>
        Answer(name, command, values, most, CancellationToken.None);

    protected override Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Rows.Count != 0)
        {
            return Rejected();
        }

        return name switch
        {
            "get" when values.Row is [string key] => Get(key, cancellationToken),
            "set" when values.Row is [string key, string text, long seconds] => Set(key, text, seconds, cancellationToken),
            "add" when values.Row is [string key, long increment, long seconds] => Add(key, increment, seconds, cancellationToken),
            "remove" when values.Row is [string key] => Remove(key, cancellationToken),
            _ => Rejected(),
        };
    }

    public void Dispose()
    {
        lock (_poolLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseIdle();
        }

        _closed.Cancel();
        _closed.Dispose();
    }

    private void CloseIdle()
    {
        lock (_poolLock)
        {
            foreach (var (idle, timer) in _idle)
            {
                timer.Dispose();
                idle.Connection.Dispose();
                idle.Dispose();
            }

            _idle.Clear();
            ForgetInterruptWhenEmpty();
        }
    }

    private void ForgetInterruptWhenEmpty()
    {
        if (_idle.Count == 0)
        {
            _interrupted.Unregister();
            _interrupted = default;
        }
    }

    private static async ValueTask LeaveCancellationAsync(CancellationToken stop)
    {
        if (stop.IsCancellationRequested)
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
    }

    private async Task<LibraryAnswer> UseAsync(Request request, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closedToken, Interrupt.Token);
        bool changing = false;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            if (!await _slots.WaitAsync(_waitLimit, stop.Token).ConfigureAwait(false))
            {
                throw RedisProblem.Blocked();
            }

            RedisConnection? connection = null;
            try
            {
                stop.CancelAfter(_commandLimit);
                byte[] key = Encode(request.Name, minimum: 1, MaxKeyBytes);
                byte[] value = request.Kind == Operation.Set ? Encode(request.Value, minimum: 0, RedisWire.MaxValueBytes) : [];
                long seconds = request.Kind is Operation.Set or Operation.Add ? Lifetime(request.Seconds) : 0;
                ReadOnlyMemory<byte> frame = request.Kind switch
                {
                    Operation.Get => RedisWire.Frame("GET"u8.ToArray(), key),
                    Operation.Set => RedisWire.Frame("SET"u8.ToArray(), key, value, "EX"u8.ToArray(), RedisWire.Decimal(seconds)),
                    Operation.Add => RedisWire.AddBlock(key, request.Increment, seconds),
                    Operation.Remove => RedisWire.Frame("DEL"u8.ToArray(), key),
                    _ => throw RedisProblem.NotAllowed(),
                };
                connection = await RentAsync(stop.Token).ConfigureAwait(false);
                LibraryAnswer answer;
                bool reusable;
                await using (stop.Token.UnsafeRegister(static state => ((RedisConnection)state!).Dispose(), connection))
                {
                    if (request.Kind == Operation.Add)
                    {
                        await connection.Wire.StartBlockAsync(stop.Token).ConfigureAwait(false);
                    }

                    stop.Token.ThrowIfCancellationRequested();
                    changing = request.Kind != Operation.Get;
                    await connection.Wire.WriteAsync(frame, stop.Token).ConfigureAwait(false);
                    (answer, reusable) = await ReadAnswerAsync(connection.Wire, request.Kind, stop.Token).ConfigureAwait(false);
                }

                stop.Token.ThrowIfCancellationRequested();
                if (reusable)
                {
                    RedisConnection completed = connection;
                    connection = null;
                    ReturnOrClose(completed, stop.Token);
                }

                return answer;
            }
            finally
            {
                connection?.Dispose();
                _slots.Release();
            }
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            await LeaveCancellationAsync(stop.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            LibraryFailure failure = RedisProblem.From(error, stop.Token);
            return new LibraryAnswer { Failure = changing ? RedisProblem.Uncertain(failure) : failure };
        }
    }

    private static async Task<(LibraryAnswer Answer, bool Reusable)> ReadAnswerAsync(
        RedisWire wire, Operation operation, CancellationToken cancellationToken)
    {
        switch (operation)
        {
            case Operation.Get:
                return (Scalar(await wire.ReadGetAsync(cancellationToken).ConfigureAwait(false)), true);
            case Operation.Set:
                await wire.ReadSetAsync(cancellationToken).ConfigureAwait(false);
                return (new LibraryAnswer(), true);
            case Operation.Add:
                RedisWire.AddReply reply = await wire.ReadAddAsync(cancellationToken).ConfigureAwait(false);
                return (reply.Problem is { } problem ? new LibraryAnswer { Failure = problem.Failure } : Scalar(reply.Value), reply.Reusable);
            case Operation.Remove:
                await wire.ReadRemoveAsync(cancellationToken).ConfigureAwait(false);
                return (new LibraryAnswer(), true);
            default:
                throw RedisProblem.NotAllowed();
        }
    }

    private async ValueTask<RedisConnection> RentAsync(CancellationToken cancellationToken)
    {
        RedisConnection.Idle? idle = TakeIdle();
        if (idle is not null)
        {
            RedisConnection? reused = await ResumeOrCloseAsync(idle, cancellationToken).ConfigureAwait(false);
            if (reused is not null)
            {
                return reused;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        RedisConnection connection = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        RedisConnection.Idle probe;
        try
        {
            probe = connection.Observe(cancellationToken);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return await ResumeOrCloseAsync(probe, cancellationToken).ConfigureAwait(false) ?? throw RedisProblem.Protocol();
    }

    private static async ValueTask<RedisConnection?> ResumeOrCloseAsync(RedisConnection.Idle idle, CancellationToken cancellationToken)
    {
        using (idle)
        {
            bool resumed = false;
            try
            {
                resumed = await idle.ResumeAsync(cancellationToken).ConfigureAwait(false);
                return resumed ? idle.Connection : null;
            }
            finally
            {
                if (!resumed)
                {
                    idle.Connection.Dispose();
                }
            }
        }
    }

    private RedisConnection.Idle? TakeIdle()
    {
        lock (_poolLock)
        {
            foreach (var (idle, timer) in _idle)
            {
                _idle.Remove(idle);
                timer.Dispose();
                ForgetInterruptWhenEmpty();
                return idle;
            }

            return null;
        }
    }

    private void ReturnOrClose(RedisConnection connection, CancellationToken cancellationToken)
    {
        RedisConnection.Idle? idle = null;
        bool pooled = false;
        try
        {
            idle = connection.Observe(cancellationToken);
            lock (_poolLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (idle.HasData)
                {
                    throw RedisProblem.Protocol();
                }

                if (!_disposed && idle.IsQuiet)
                {
                    var timer = new Timer(_ => Expire(idle), null, _idleLimit, Timeout.InfiniteTimeSpan);
                    _idle.Add(idle, timer);
                    pooled = true;
                    if (_idle.Count == 1)
                    {
                        _interrupted = Interrupt.Token.UnsafeRegister(static state => ((RedisStore)state!).CloseIdle(), this);
                    }
                }
            }
        }
        finally
        {
            if (!pooled)
            {
                connection.Dispose();
                idle?.Dispose();
            }
        }
    }

    private void Expire(RedisConnection.Idle idle)
    {
        lock (_poolLock)
        {
            if (_idle.Remove(idle, out Timer? timer))
            {
                timer.Dispose();
                idle.Connection.Dispose();
                idle.Dispose();
                ForgetInterruptWhenEmpty();
            }
        }
    }

    private async ValueTask<RedisConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ConnectLimit);
        RedisConnection? connection = null;
        bool connected = false;
        try
        {
            connection = await _connect(deadline.Token).ConfigureAwait(false);
            await using (deadline.Token.UnsafeRegister(static state => ((RedisConnection)state!).Dispose(), connection))
            {
                await connection.Wire.SignInAsync(_address, deadline.Token).ConfigureAwait(false);
            }

            deadline.Token.ThrowIfCancellationRequested();
            connected = true;
            return connection;
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            LibraryFailure failure = RedisProblem.From(error, deadline.Token, opening: true);
            throw new RedisProblem(failure.Kind, failure.Message);
        }
        finally
        {
            if (!connected)
            {
                connection?.Dispose();
            }
        }
    }

    private static byte[] Encode(string? text, int minimum, int maximum)
    {
        if (text is null || text.Length < minimum || text.Length > maximum)
        {
            throw RedisProblem.NotAllowed();
        }

        try
        {
            if (RedisWire.Utf8.GetByteCount(text) > maximum)
            {
                throw RedisProblem.NotAllowed();
            }

            return RedisWire.Utf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            throw RedisProblem.NotAllowed();
        }
    }

    private static long Lifetime(long seconds) => seconds is >= 1 and <= MaxSeconds ? seconds : throw RedisProblem.NotAllowed();

    private static LibraryAnswer Scalar(object? value) => new() { Rows = [[value]] };

    private static Task<LibraryAnswer> Rejected() => Task.FromResult(new LibraryAnswer { Failure = RedisProblem.NotAllowed().Failure });

    private enum Operation { Get, Set, Add, Remove }

    private readonly record struct Request(Operation Kind, string Name, string? Value = null, long Increment = 0, long Seconds = 0);

    private static class Interrupt
    {
        private static readonly CancellationTokenSource Stop = new();

        static Interrupt() => Console.CancelKeyPress += static (_, _) => Stop.Cancel();

        internal static CancellationToken Token => Stop.Token;
    }
}
