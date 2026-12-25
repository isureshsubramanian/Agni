namespace Agni.Web.Tests.FilesCalls;

internal sealed class CountedDownload : Stream
{
    internal long Written { get; private set; }
    internal int LargestWrite { get; private set; }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => Written;
    public override long Position { get => Written; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() { }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Written += count;
        LargestWrite = Math.Max(count, LargestWrite);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Written += buffer.Length;
        LargestWrite = Math.Max(buffer.Length, LargestWrite);
        return ValueTask.CompletedTask;
    }
}
