namespace Agni.Web.Access;

internal static class PasswordWork
{
    private static readonly PasswordQueue s_queue = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 4));

    internal static async ValueTask<(bool Entered, T? Value)> RunAsync<T>(PasswordOwner owner, Func<T> work, CancellationToken cancellationToken)
    {
        if (!await s_queue.EnterAsync(owner, cancellationToken).ConfigureAwait(false))
            return (false, default);

        try
        {
            return (true, await Task.Run(work, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            s_queue.Leave();
        }
    }
}
