namespace Agni.Web.Access;

public interface IAccessStore
{
    ValueTask<TResult> ExecuteAsync<TResult>(
        TimeProvider clock,
        Func<IAccessTransaction, DateTimeOffset, TResult> operation,
        CancellationToken cancellationToken);
}
