namespace Agni.Web.Access;

public sealed class MemoryAccessStore : IAccessStore, IDisposable
{
    internal Func<AccessAccount, CancellationToken, ValueTask<AccessAccount?>>? KeepPerson { get; init; }

    private readonly SemaphoreSlim _gate = new(1);
    private readonly SessionWatches _watches = new();
    private MemoryAccessState _state = MemoryAccessState.Empty;
    private DateTimeOffset _nextCleanup = DateTimeOffset.MinValue;

    async ValueTask<TResult> IAccessStore.ExecuteAsync<TResult>(
        TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = AccessTime.Now(clock);
            if (now >= _nextCleanup)
            {
                _state = _state.WithoutExpired(now, out IReadOnlyList<string> ended);
                _watches.EndAll(ended);
                _nextCleanup = now.AddMinutes(1);
            }

            var transaction = new MemoryAccessTransaction(_state, now, _watches) { KeepPerson = KeepPerson };
            TResult result = await operation(transaction, now, cancellationToken).ConfigureAwait(false);
            _state = transaction.State;
            _watches.EndAll(transaction.EndedSessions);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
