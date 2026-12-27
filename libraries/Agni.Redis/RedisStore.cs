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

    private readonly Func<CancellationToken, ValueTask<Stream>> _connect;
    private readonly RedisAddress _address;
    private readonly SemaphoreSlim _slots = new(PoolSize, PoolSize);
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationToken _closedToken;
    private readonly TimeSpan _commandLimit;
    private readonly TimeSpan _waitLimit;
    private int _disposed;

    private RedisStore(RedisAddress address, Func<CancellationToken, ValueTask<Stream>>? connect, TimeSpan? commandLimit, TimeSpan? waitLimit)
    {
        _address = address;
        _connect = connect ?? address.ConnectAsync;
        _closedToken = _closed.Token;
        _commandLimit = commandLimit ?? CommandLimit;
        _waitLimit = waitLimit ?? WaitLimit;
    }

    internal static async Task<LibraryOpening> OpenAsync(
        string? address, CancellationToken cancellationToken,
        Func<CancellationToken, ValueTask<Stream>>? connect = null, TimeSpan? commandLimit = null, TimeSpan? waitLimit = null)
    {
        if (LibraryTests.IsActive)
        {
            return new LibraryOpening(null, new LibraryFailure("NotAllowed", "Redis cannot open a live connection inside an Agni test."));
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Interrupt.Token);
        stop.Token.ThrowIfCancellationRequested();
        RedisStore? store = null;
        try
        {
            store = new RedisStore(RedisAddress.Parse(address), connect, commandLimit, waitLimit);
            await using Stream probe = await store.ConnectAsync(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return new LibraryOpening(store, null);
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            store?.Dispose();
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
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _closed.Cancel();
            _closed.Dispose();
        }
    }

    private async Task<LibraryAnswer> UseAsync(Request request, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closedToken, Interrupt.Token);
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            byte[] key = Encode(request.Name, minimum: 1, MaxKeyBytes);
            byte[] value = request.Kind == Operation.Set ? Encode(request.Value, minimum: 0, RedisWire.MaxValueBytes) : [];
            long seconds = request.Kind is Operation.Set or Operation.Add ? Lifetime(request.Seconds) : 0;
            if (!await _slots.WaitAsync(_waitLimit, stop.Token).ConfigureAwait(false))
            {
                throw RedisProblem.Blocked();
            }

            try
            {
                stop.CancelAfter(_commandLimit);
                await using Stream stream = await ConnectAsync(stop.Token).ConfigureAwait(false);
                await using CancellationTokenRegistration abort = stop.Token.UnsafeRegister(static state => Abort((Stream)state!), stream);
                LibraryAnswer answer = await RunAsync(new RedisWire(stream), request.Kind, key, value, request.Increment, seconds, stop.Token).ConfigureAwait(false);
                stop.Token.ThrowIfCancellationRequested();
                return answer;
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new LibraryAnswer { Failure = RedisProblem.From(error, stop.Token) };
        }
    }

    private static async Task<LibraryAnswer> RunAsync(
        RedisWire wire, Operation operation, byte[] key, byte[] value, long increment, long seconds, CancellationToken cancellationToken)
    {
        switch (operation)
        {
            case Operation.Get:
                return Scalar(await wire.GetAsync(key, cancellationToken).ConfigureAwait(false));
            case Operation.Set:
                await wire.SetAsync(key, value, seconds, cancellationToken).ConfigureAwait(false);
                return new LibraryAnswer();
            case Operation.Add:
                return Scalar(await wire.AddAsync(key, increment, seconds, cancellationToken).ConfigureAwait(false));
            case Operation.Remove:
                await wire.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
                return new LibraryAnswer();
            default:
                throw RedisProblem.NotAllowed();
        }
    }

    private async ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ConnectLimit);
        Stream? stream = null;
        try
        {
            stream = await _connect(deadline.Token).ConfigureAwait(false);
            await using CancellationTokenRegistration abort = deadline.Token.UnsafeRegister(static state => Abort((Stream)state!), stream);
            await new RedisWire(stream).SignInAsync(_address, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return stream;
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
            if (stream is not null)
            {
                Abort(stream);
            }

            LibraryFailure failure = RedisProblem.From(error, deadline.Token, opening: true);
            throw new RedisProblem(failure.Kind, failure.Message);
        }
    }

    private static void Abort(Stream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception error) when (RedisProblem.IsExpected(error))
        {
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
