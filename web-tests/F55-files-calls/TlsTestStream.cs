using System.IO.Pipelines;

namespace Agni.Web.Tests.FilesCalls;

internal sealed class TlsTestStream(PipeReader input, PipeWriter output) : Stream
{
    private readonly Stream reader = input.AsStream();
    private readonly Stream writer = output.AsStream();

    internal static (Stream Client, Stream Server) Pair()
    {
        var toClient = new Pipe();
        var toServer = new Pipe();
        return (new TlsTestStream(toClient.Reader, toServer.Writer), new TlsTestStream(toServer.Reader, toClient.Writer));
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override Task FlushAsync(CancellationToken cancellationToken) => writer.FlushAsync(cancellationToken);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        reader.ReadAsync(buffer, cancellationToken);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(buffer, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            writer.Dispose();
            reader.Dispose();
        }

        base.Dispose(disposing);
    }
}
