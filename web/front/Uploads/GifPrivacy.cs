namespace AgniWeb.Front;

internal static class GifPrivacy
{
    internal static byte[]? Clean(ReadOnlySpan<byte> source, long maxPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length < 14 || !(source.StartsWith("GIF87a"u8) || source.StartsWith("GIF89a"u8)))
            return null;

        int canvasWidth = ReadUInt16(source, 6);
        int canvasHeight = ReadUInt16(source, 8);
        long canvasPixels = (long)canvasWidth * canvasHeight;
        if (canvasPixels <= 0 || canvasPixels > maxPixels)
            return null;

        int position = 13 + ColorTableLength(source[10]);
        if (position >= source.Length)
            return null;

        using var output = new MemoryStream(source.Length);
        output.Write(source[..position]);
        long remainingPixels = maxPixels;
        int controlStart = -1;
        bool hasFrame = false;

        while (position < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = position;
            int available = source.Length - start;
            switch (source[start])
            {
                case 0x3B:
                    if (!hasFrame || available != 1)
                        return null;
                    output.WriteByte(0x3B);
                    return output.ToArray();
                case 0x21:
                    if (available < 3)
                        return null;
                    byte label = source[start + 1];
                    int firstLength = source[start + 2];
                    if (label == 0xF9)
                    {
                        if (available < 8 || firstLength != 4 || source[start + 7] != 0)
                            return null;
                        controlStart = start;
                        position = start + 8;
                        break;
                    }
                    if ((label == 0xFF && firstLength != 11) || (label == 0x01 && firstLength != 12))
                        return null;
                    position = start + 2;
                    if (!TrySkipSubBlocks(source, ref position, cancellationToken))
                        return null;
                    if (label == 0x01)
                        controlStart = -1;
                    break;
                case 0x2C:
                    if (available < 12)
                        return null;
                    int width = ReadUInt16(source, start + 5);
                    int height = ReadUInt16(source, start + 7);
                    long framePixels = (long)width * height;
                    if (framePixels <= 0 || framePixels > remainingPixels
                        || ReadUInt16(source, start + 1) + width > canvasWidth
                        || ReadUInt16(source, start + 3) + height > canvasHeight)
                        return null;
                    remainingPixels -= framePixels;
                    position = start + 10 + ColorTableLength(source[start + 9]);
                    if (source.Length - position < 2 || source[position] is < 2 or > 8 || source[position + 1] == 0)
                        return null;
                    position++;
                    if (!TrySkipSubBlocks(source, ref position, cancellationToken))
                        return null;
                    if (controlStart >= 0)
                        output.Write(source.Slice(controlStart, 8));
                    output.Write(source[start..position]);
                    controlStart = -1;
                    hasFrame = true;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }
    private static int ReadUInt16(ReadOnlySpan<byte> source, int offset) => source[offset] | (source[offset + 1] << 8);
    private static int ColorTableLength(byte packed) => (packed & 0x80) == 0 ? 0 : 3 << ((packed & 0x07) + 1);
    private static bool TrySkipSubBlocks(ReadOnlySpan<byte> source, ref int position, CancellationToken cancellationToken)
    {
        while (position < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = source[position++];
            if (length == 0) return true;
            if (length > source.Length - position) return false;
            position += length;
        }
        return false;
    }
}
