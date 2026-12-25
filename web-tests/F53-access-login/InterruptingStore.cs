using Agni.Web.Access;

namespace Agni.Web.Tests.Access;

internal sealed class InterruptingStore(IAccessStore store, int interruptedCall, Action interrupt) : IAccessStore
{
    private int _calls;

    ValueTask<TResult> IAccessStore.ExecuteAsync<TResult>(TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _calls) >= interruptedCall)
            interrupt();

        return store.ExecuteAsync(clock, operation, cancellationToken);
    }
}
