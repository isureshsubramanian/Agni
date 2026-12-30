using System.Buffers.Binary;

namespace AgniWeb.Front;

internal static class WebpPrivacy
{
    private const int RiffHeaderSize = 12;
    private const int ChunkHeaderSize = 8;
    private const int ExtendedSize = 10;
    private const byte AnimationFlag = 0x02;
    private const byte AlphaFlag = 0x10;

    internal static byte[]? Clean(ReadOnlySpan<byte> source, long maxPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length < RiffHeaderSize || !source[..4].SequenceEqual("RIFF"u8) || !source.Slice(8, 4).SequenceEqual("WEBP"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(source[4..]) + 8L != source.Length) return null;
        ReadOnlySpan<byte> extended = default, alpha = default, image = default;
        var lossless = false;
        var offset = RiffHeaderSize;
        while (offset < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length - offset < ChunkHeaderSize) return null;
            var id = source.Slice(offset, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(source[(offset + 4)..]);
            var first = offset == RiffHeaderSize;
            offset += ChunkHeaderSize;
            if (size + (size & 1) > source.Length - offset) return null;
            var payload = source.Slice(offset, (int)size);
            offset += (int)(size + (size & 1));
            var isLossless = id.SequenceEqual("VP8L"u8);
            if (id.SequenceEqual("VP8X"u8))
            {
                if (!first || payload.Length != ExtendedSize || (payload[0] & AnimationFlag) != 0) return null;
                extended = payload;
            }
            else if (isLossless || id.SequenceEqual("VP8 "u8))
            {
                if ((!first && extended.IsEmpty) || !image.IsEmpty || payload.IsEmpty) return null;
                image = payload;
                lossless = isLossless;
            }
            else if (id.SequenceEqual("ALPH"u8))
            {
                if (extended.IsEmpty || !alpha.IsEmpty || !image.IsEmpty || payload.Length < 2) return null;
                alpha = payload;
            }
            else if (first || id.SequenceEqual("ANIM"u8) || id.SequenceEqual("ANMF"u8)) return null;
        }
        if (!TryReadDimensions(image, lossless, out var width, out var height)) return null;
        var pixels = (long)width * height;
        if (pixels > maxPixels) return null;
        if (!extended.IsEmpty && (ReadUInt24(extended[4..]) + 1 != width || ReadUInt24(extended[7..]) + 1 != height)) return null;
        if (!alpha.IsEmpty)
        {
            var compression = alpha[0] & 3;
            if (lossless || (extended[0] & AlphaFlag) == 0 || compression > 1 || ((alpha[0] >> 4) & 3) > 1
                || (compression == 0 && alpha.Length - 1L != pixels)) return null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var output = new byte[RiffHeaderSize + ChunkLength(extended) + ChunkLength(alpha) + ChunkLength(image)];
        "RIFF"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)(output.Length - 8));
        "WEBP"u8.CopyTo(output.AsSpan(8));
        var position = Append(output, RiffHeaderSize, "VP8X"u8, extended);
        if (!extended.IsEmpty)
        {
            var header = output.AsSpan(RiffHeaderSize + ChunkHeaderSize, 4);
            header.Clear();
            header[0] = (byte)(extended[0] & AlphaFlag);
        }
        position = Append(output, position, "ALPH"u8, alpha);
        position = Append(output, position, lossless ? "VP8L"u8 : "VP8 "u8, image);
        cancellationToken.ThrowIfCancellationRequested();
        return position == output.Length ? output : null;
    }
    private static bool TryReadDimensions(ReadOnlySpan<byte> data, bool lossless, out int width, out int height)
    {
        width = height = 0;
        if (data.Length < (lossless ? 6 : 11)) return false;
        if (lossless)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            (width, height) = ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            return data[0] == 0x2F && bits >> 29 == 0;
        }
        var tag = ReadUInt24(data);
        width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        return (tag & 1) == 0 && ((tag >> 1) & 7) <= 3 && (tag & 0x10) != 0 && tag >> 5 <= data.Length - 10
            && data[3] == 0x9D && data[4] == 0x01 && data[5] == 0x2A && width > 0 && height > 0;
    }
    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);
    private static int ChunkLength(ReadOnlySpan<byte> data) => data.IsEmpty ? 0 : ChunkHeaderSize + data.Length + (data.Length & 1);
    private static int Append(Span<byte> output, int offset, ReadOnlySpan<byte> id, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return offset;
        id.CopyTo(output[offset..]);
        BinaryPrimitives.WriteUInt32LittleEndian(output[(offset + 4)..], (uint)data.Length);
        data.CopyTo(output[(offset + ChunkHeaderSize)..]);
        return offset + ChunkLength(data);
    }
}
