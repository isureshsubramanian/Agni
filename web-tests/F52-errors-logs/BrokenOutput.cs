namespace Agni.Web.Tests.ErrorsLogs;

internal sealed class BrokenOutput : MemoryStream
{
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new IOException("The output broke."));
}
