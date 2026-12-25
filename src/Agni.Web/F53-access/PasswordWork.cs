namespace Agni.Web.Access;

internal static class PasswordWork
{
    private const int QueueLimit = 200;
    private static readonly SemaphoreSlim s_workers = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
    private static int s_waiting;

    internal static async ValueTask<(bool Entered, T? Value)> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
            return (false, default);

        try
        {
            return (true, await Task.Run(work, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            s_workers.Release();
        }
    }

    private static async ValueTask<bool> EnterAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref s_waiting) > QueueLimit)
        {
            Interlocked.Decrement(ref s_waiting);
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }

        try
        {
            await s_workers.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            Interlocked.Decrement(ref s_waiting);
        }
    }
}
