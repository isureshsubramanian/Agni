using System.Net;
using System.Threading.Channels;

namespace Agni.Web.Access;

public sealed class PasswordResetRequests : IAsyncDisposable
{
    private const int QueueLimit = 1000;
    private static readonly TimeSpan s_deliveryLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_stopLimit = TimeSpan.FromSeconds(5);
    private readonly Channel<(string Name, IPAddress? Network)> _accounts = Channel.CreateBounded<(string Name, IPAddress? Network)>(QueueLimit);
    private readonly WaitingShare _share = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly AccessLogin _login;
    private readonly Func<string, string, CancellationToken, Task> _deliver;
    private readonly Task _worker;
    private long _failures;
    private int _disposed;
    private int _waiting;

    public PasswordResetRequests(AccessLogin login, Func<string, string, CancellationToken, Task> deliver)
    {
        _login = login;
        _deliver = deliver;
        _worker = Task.Run(DeliverAllAsync);
    }

    public long Failures => Interlocked.Read(ref _failures);

    internal bool IsIdle => Volatile.Read(ref _waiting) == 0;

    public void Request(string? account, IPAddress? network = null)
    {
        if (AccessLogin.AccountName(account) is not { } name)
            return;

        if (!_share.Take(network))
        {
            Interlocked.Increment(ref _failures);
            return;
        }

        Interlocked.Increment(ref _waiting);
        if (!_accounts.Writer.TryWrite((name, network)))
        {
            Interlocked.Decrement(ref _waiting);
            _share.Release(network);
            Interlocked.Increment(ref _failures);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _accounts.Writer.TryComplete();
        try
        {
            await _worker.WaitAsync(s_stopLimit, _login.Clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
            await _worker.ConfigureAwait(false);
        }

        _stopping.Dispose();
    }

    private async Task DeliverAllAsync()
    {
        await foreach ((string account, IPAddress? network) in _accounts.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            using var deadline = new CancellationTokenSource(s_deliveryLimit, _login.Clock);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, deadline.Token);
            try
            {
                await Task.Run(() => DeliverAsync(account, limit.Token), CancellationToken.None).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _failures);
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
                _share.Release(network);
            }
        }
    }

    private async Task DeliverAsync(string account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? code = await _login.IssueResetCodeAsync(account, cancellationToken).ConfigureAwait(false);
        if (code is not null)
            await _deliver(account, code, cancellationToken).ConfigureAwait(false);
    }
}
