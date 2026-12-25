using System.Buffers.Binary;
using System.Text;

namespace Agni.Web.Tests.FilesCalls;

internal static class ImageSamples
{
    internal static byte[] Png(params byte[][] extra) => Png(100, extra);

    internal static byte[] Png(int imageBytes, params byte[][] extra) =>
        [0x89, .. "PNG\r\n\x1a\n"u8, .. Chunk("IHDR", [0, 0, 0, 10, 0, 0, 0, 10, 8, 2, 0, 0, 0]),
            .. extra.SelectMany(static part => part), .. Chunk("IDAT", new byte[imageBytes]), .. Chunk("IEND", [])];

    internal static byte[] PngOfSize(uint width, uint height)
    {
        byte[] picture = Png();
        BinaryPrimitives.WriteUInt32BigEndian(picture.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(picture.AsSpan(20), height);
        return picture;
    }

    internal static byte[] JpegOfSize(ushort width, ushort height)
    {
        byte[] picture = Jpeg([]);
        BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(7), height);
        BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(9), width);
        return picture;
    }

    internal static byte[] JpegWithScans(int count)
    {
        byte[] scan = [.. Segment(0xda, [1, 1, 0, 0, 63, 0]), 5];
        return [.. Jpeg([])[..15], .. Enumerable.Repeat(scan, count).SelectMany(static part => part), 0xff, 0xd9];
    }

    internal static byte[] CheckedChunk(string kind, byte[] bytes)
    {
        byte[] chunk = Chunk(kind, bytes);
        uint rest = uint.MaxValue;
        foreach (byte value in chunk.AsSpan(4, bytes.Length + 4))
        {
            rest ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                rest = (rest & 1) == 0 ? rest >> 1 : (rest >> 1) ^ 0xedb88320;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(bytes.Length + 8), ~rest);
        return chunk;
    }

    internal static byte[] Chunk(string kind, byte[] bytes)
    {
        byte[] chunk = new byte[bytes.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, bytes.Length);
        Encoding.ASCII.GetBytes(kind, chunk.AsSpan(4));
        bytes.CopyTo(chunk, 8);
        return chunk;
    }

    internal static byte[] Jpeg(byte[][] extra, byte[]? scan = null) =>
        [0xff, 0xd8, .. extra.SelectMany(static part => part),
            .. Segment(0xc0, [8, 0, 10, 0, 10, 1, 1, 0x11, 0]),
            .. Segment(0xda, [1, 1, 0, 0, 63, 0]),
            .. scan ?? [5, 0xff, 0, 6, 0xff, 0xd0, 7], 0xff, 0xd9];

    internal static byte[] Segment(byte marker, byte[] bytes) =>
        [0xff, marker, (byte)((bytes.Length + 2) >> 8), (byte)(bytes.Length + 2), .. bytes];

    internal static byte[] JpegProfile(byte index, byte count, int length) =>
        Segment(0xe2, [.. "ICC_PROFILE\0"u8, index, count, .. new byte[length]]);
}
