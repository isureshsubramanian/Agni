using System.Reflection;
using Agni.Web.Access;

namespace Agni.Web.Tests.Access;

internal sealed class CountingStore(IAccessStore store) : IAccessStore
{
    private int _transactions;
    private int _reads;
    private int _writes;

    internal int Transactions => _transactions;

    public override string ToString() => $"transactions {_transactions}, reads {_reads}, writes {_writes}";

    ValueTask<TResult> IAccessStore.ExecuteAsync<TResult>(TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _transactions);
        return store.ExecuteAsync(clock, (transaction, now, token) =>
        {
            IAccessTransaction counted = DispatchProxy.Create<IAccessTransaction, CountedTransaction>();
            ((CountedTransaction)counted).Of(transaction, Count);
            return operation(counted, now, token);
        }, cancellationToken);
    }

    private void Count(string name)
    {
        bool reads = name.StartsWith("Find", StringComparison.Ordinal) || name.StartsWith("Read", StringComparison.Ordinal) ||
            name.StartsWith("Count", StringComparison.Ordinal) || name.StartsWith("List", StringComparison.Ordinal) || name.StartsWith("Has", StringComparison.Ordinal);
        Interlocked.Increment(ref reads ? ref _reads : ref _writes);
    }
}
