namespace Agni.Web.Tests.ErrorsLogs;

internal sealed class GatedOutput : MemoryStream
{
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SemaphoreSlim Writes { get; } = new(0);

    public Task Started => started.Task;

    public Task Finished => finished.Task;

    public void Release() => released.TrySetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        started.TrySetResult();
        try
        {
            await released.Task.ConfigureAwait(false);
            await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            Writes.Release();
        }
        finally
        {
            finished.TrySetResult();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Writes.Dispose();
        }

        base.Dispose(disposing);
    }
}
