namespace Agni.Web;

internal sealed class JpegProfile
{
    private readonly byte[]?[] parts = new byte[255][];
    private int count;
    private int expectedCount;
    private int size;
    private bool refused;

    internal void Add(ReadOnlySpan<byte> segment)
    {
        if (refused)
        {
            return;
        }

        if (segment.Length < 15)
        {
            refused = true;
            return;
        }

        int index = segment[12] - 1;
        int total = segment[13];
        int length = segment.Length - 14;
        if (index < 0 || index >= total || (expectedCount != 0 && expectedCount != total) ||
            parts[index] is not null || size + length > ImageUpload.MaxProfileBytes)
        {
            refused = true;
            return;
        }

        size += length;
        expectedCount = total;
        parts[index] = segment.ToArray();
        count++;
    }

    internal async Task WriteAsync(Stream output, byte[] header, CancellationToken token)
    {
        if (refused || count != expectedCount)
        {
            return;
        }

        for (int index = 0; index < count; index++)
        {
            await JpegUpload.WriteSegmentAsync(output, header, 0xe2, parts[index]!, token).ConfigureAwait(false);
        }
    }
}
