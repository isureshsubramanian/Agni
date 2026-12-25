using System.Threading.Channels;

namespace Agni.Web.Access;

public sealed class PasswordResetRequests : IAsyncDisposable
{
    private const int QueueLimit = 1000;
    private static readonly TimeSpan s_deliveryLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_stopLimit = TimeSpan.FromSeconds(5);
    private readonly Channel<string> _accounts = Channel.CreateBounded<string>(QueueLimit);
    private readonly CancellationTokenSource _stopping = new();
    private readonly AccessLogin _login;
    private readonly Func<string, string, CancellationToken, Task> _deliver;
    private readonly Task _worker;
    private long _failures;
    private int _disposed;

    public PasswordResetRequests(AccessLogin login, Func<string, string, CancellationToken, Task> deliver)
    {
        _login = login;
        _deliver = deliver;
        _worker = Task.Run(DeliverAllAsync);
    }

    public long Failures => Interlocked.Read(ref _failures);

    public void Request(string? account)
    {
        if (AccessLogin.AccountName(account) is { } name && !_accounts.Writer.TryWrite(name))
            Interlocked.Increment(ref _failures);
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
        await foreach (string account in _accounts.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            using var deadline = new CancellationTokenSource(s_deliveryLimit, _login.Clock);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, deadline.Token);
            try
            {
                await DeliverAsync(account, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _failures);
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
