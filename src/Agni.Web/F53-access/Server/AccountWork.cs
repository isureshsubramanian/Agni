using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace Agni.Web.Access;

internal sealed class AccountWork : IAsyncDisposable
{
    public const string LogKind = "account-message";

    private const int QueueLimit = 1000;

    private static readonly TimeSpan s_workLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan s_stopLimit = TimeSpan.FromSeconds(5);

    private readonly Channel<Func<CancellationToken, Task>>[] _rooms =
        [.. Enum.GetValues<AccountRoom>().Select(static _ => Channel.CreateBounded<Func<CancellationToken, Task>>(QueueLimit))];

    private readonly WaitingShare _share = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Func<OutgoingMessage, CancellationToken, Task<bool>> _send;
    private readonly IRequestLog _log;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _workLimit;
    private readonly Task _workers;
    private long _failures;
    private int _waiting;

    public AccountWork(Func<OutgoingMessage, CancellationToken, Task<bool>> send, IRequestLog log, TimeProvider clock, TimeSpan? workLimit = null)
    {
        _workLimit = workLimit ?? s_workLimit;
        _send = send;
        _log = log;
        _clock = clock;
        using (ExecutionContext.SuppressFlow())
        {
            _workers = Task.WhenAll(_rooms.Select(room => Task.Run(() => WorkAsync(room.Reader))));
        }
    }

    public long Failures => Interlocked.Read(ref _failures);

    internal bool IsIdle => Volatile.Read(ref _waiting) == 0;

    public bool Post(AccountRoom room, Func<CancellationToken, Task> work)
    {
        Interlocked.Increment(ref _waiting);
        bool taken = _rooms[(int)room].Writer.TryWrite(work);
        if (!taken)
        {
            Interlocked.Decrement(ref _waiting);
            Failed("queue full");
        }

        return taken;
    }

    public void PostSignUp(IPAddress network, Func<CancellationToken, Task> work)
    {
        if (!_share.Take(network))
        {
            Failed("queue full");
            return;
        }

        bool taken = Post(AccountRoom.SignUps, async token =>
        {
            try
            {
                await work(token).ConfigureAwait(false);
            }
            finally
            {
                _share.Release(network);
            }
        });
        if (!taken)
        {
            _share.Release(network);
        }
    }

    public void Post(OutgoingMessage message) => Post(AccountRoom.Warnings, token => SendAsync(message, token));

    public async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        bool sent;
        try
        {
            sent = await _send(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is not OutOfMemoryException)
        {
            sent = false;
        }

        if (!sent)
        {
            Failed(message.Kind);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (Channel<Func<CancellationToken, Task>> room in _rooms)
        {
            room.Writer.TryComplete();
        }

        try
        {
            await _workers.WaitAsync(s_stopLimit, _clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
            await _workers.ConfigureAwait(false);
        }

        _stopping.Dispose();
    }

    private async Task WorkAsync(ChannelReader<Func<CancellationToken, Task>> waiting)
    {
        await foreach (Func<CancellationToken, Task> work in waiting.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            using var deadline = new CancellationTokenSource(_workLimit, _clock);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, deadline.Token);
            try
            {
                await Task.Run(() => work(limit.Token), CancellationToken.None).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception problem) when (problem is not OutOfMemoryException)
            {
                Failed("work stopped");
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }
        }
    }

    private void Failed(string what)
    {
        Interlocked.Increment(ref _failures);
        try
        {
            _log.Write(new RequestLogLine(_clock.GetUtcNow(), LogKind, null, 0, 0, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), null,
                "account message not sent", what));
        }
        catch (Exception problem) when (problem is not OutOfMemoryException)
        {
        }
    }
}
