namespace Agni.Web.Access;

public sealed class MemoryAccessStore : IAccessStore, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<(Type Type, string Key), MemoryAccessEntry> _entries = [];
    private DateTimeOffset _nextCleanup = DateTimeOffset.MinValue;

    public async ValueTask<TResult> ExecuteAsync<TResult>(
        TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, TResult> operation,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = clock.GetUtcNow();
            if (now >= _nextCleanup)
            {
                foreach (var key in _entries.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
                {
                    MemoryAccessEntry entry = _entries[key];
                    _entries.Remove(key);
                    AccessCancellation.Signal(entry.Removal);
                }

                _nextCleanup = now.AddMinutes(1);
            }

            var transaction = new MemoryAccessTransaction(_entries, now);
            TResult result = operation(transaction, now);
            transaction.Commit();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
