namespace Agni.Web;

internal sealed class PictureInput(Stream source)
{
    private readonly byte[] buffer = new byte[16384];
    private int start;
    private int end;

    internal long Length => source.Length;

    internal async ValueTask<ReadOnlyMemory<byte>> PeekAsync(CancellationToken token)
    {
        if (start == end)
        {
            start = 0;
            end = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (end == 0)
            {
                throw ImageUpload.BadPicture();
            }
        }

        return buffer.AsMemory(start, end - start);
    }

    internal void Consume(int count) => start += count;

    internal async ValueTask ReadAsync(Memory<byte> target, CancellationToken token)
    {
        while (target.Length > 0)
        {
            ReadOnlyMemory<byte> unread = await PeekAsync(token).ConfigureAwait(false);
            int count = Math.Min(unread.Length, target.Length);
            unread[..count].CopyTo(target);
            target = target[count..];
            Consume(count);
        }
    }

    internal async ValueTask CopyAsync(Stream? output, long count, CancellationToken token)
    {
        while (count > 0)
        {
            ReadOnlyMemory<byte> unread = await PeekAsync(token).ConfigureAwait(false);
            int part = (int)Math.Min(unread.Length, count);
            if (output is not null)
            {
                await output.WriteAsync(unread[..part], token).ConfigureAwait(false);
            }

            Consume(part);
            count -= part;
        }
    }
}
