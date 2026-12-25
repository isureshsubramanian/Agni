namespace Agni.Web.Tests.ErrorsLogs;

internal sealed class InterruptedOutput(int failures) : MemoryStream
{
    private readonly TaskCompletionSource recovered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int remaining = failures;

    public Task Recovered => recovered.Task;

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (remaining > 0)
        {
            remaining--;
            Write(buffer.Span[..(buffer.Length / 2)]);
            return ValueTask.FromException(new IOException("The output was interrupted."));
        }

        Write(buffer.Span);
        recovered.TrySetResult();
        return ValueTask.CompletedTask;
    }
}
