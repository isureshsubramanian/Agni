namespace Agni.Web.Access;

internal static class AccessCancellation
{
    internal static void Signal(CancellationTokenSource? source)
    {
        if (source is not null)
            _ = NotifyAsync(source);
    }

    private static async Task NotifyAsync(CancellationTokenSource source)
    {
        try
        {
            await source.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
        }
    }
}
