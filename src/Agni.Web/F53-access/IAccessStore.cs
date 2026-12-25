namespace Agni.Web.Access;

public interface IAccessStore
{
    internal ValueTask<TResult> ExecuteAsync<TResult>(
        TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken);
}
