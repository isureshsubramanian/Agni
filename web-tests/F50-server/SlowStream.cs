namespace Agni.Web.Tests.Server;

internal sealed class SlowStream(ManualClock clock, TimeSpan each) : MemoryStream
{
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        clock.Advance(each);
        cancellationToken.ThrowIfCancellationRequested();
        await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }
}
