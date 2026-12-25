using Agni.Web.Access;

namespace Agni.Web.Tests.Access;

internal sealed class InterruptingStore(IAccessStore store, int interruptedCall, Action interrupt) : IAccessStore
{
    private int _calls;

    public ValueTask<TResult> ExecuteAsync<TResult>(
        TimeProvider clock, Func<IAccessTransaction, DateTimeOffset, TResult> operation, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _calls) >= interruptedCall)
            interrupt();

        return store.ExecuteAsync(clock, operation, cancellationToken);
    }
}
