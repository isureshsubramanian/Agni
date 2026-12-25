using System.Buffers.Binary;

namespace Agni.Web;

internal static class JpegUpload
{
    private const int MaxScans = 100;

    internal static async Task RewriteAsync(PictureInput input, Stream output, CancellationToken token)
    {
        byte[] header = new byte[4];
        byte[] segment = new byte[65533];
        var profile = new JpegProfile();
        bool sized = false;
        int scans = 0;
        bool orientationSeen = false;
        int marker = await ReadMarkerAsync(input, header, token).ConfigureAwait(false);
        while (true)
        {
            if (marker == 0xd9)
            {
                if (!sized || scans == 0)
                {
                    throw ImageUpload.BadPicture();
                }

                await output.WriteAsync(new byte[] { 0xff, 0xd9 }, token).ConfigureAwait(false);
                return;
            }

            if (marker is 0 or 1 or 0xd8 or >= 0xd0 and <= 0xd7)
            {
                throw ImageUpload.BadPicture();
            }

            await input.ReadAsync(header.AsMemory(2, 2), token).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) - 2;
            if (length < 0)
            {
                throw ImageUpload.BadPicture();
            }

            Memory<byte> payload = segment.AsMemory(0, length);
            await input.ReadAsync(payload, token).ConfigureAwait(false);
            if (!JpegSegments.IsExact(marker, payload.Span))
            {
                throw ImageUpload.BadPicture();
            }

            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                ImageUpload.CheckDimensions(BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(3)),
                    BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(1)));
                sized = true;
            }

            switch (marker)
            {
                case 0xe0 when length >= 14 && payload.Span.StartsWith("JFIF\0"u8):
                    segment[12] = 0;
                    segment[13] = 0;
                    await WriteSegmentAsync(output, header, marker, payload[..14], token).ConfigureAwait(false);
                    break;
                case 0xe1 when !orientationSeen:
                    int orientation = ReadOrientation(payload.Span);
                    orientationSeen = orientation is >= 1 and <= 8;
                    if (orientationSeen && orientation != 1)
                    {
                        byte[] exif = [.. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3,
                            0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];
                        await WriteSegmentAsync(output, header, marker, exif, token).ConfigureAwait(false);
                    }

                    break;
                case 0xe2 when scans == 0 && payload.Span.StartsWith("ICC_PROFILE\0"u8):
                    profile.Add(payload.Span);
                    break;
                case 0xee when length >= 12 && payload.Span.StartsWith("Adobe"u8):
                    byte[] adobe = [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, segment[11]];
                    await WriteSegmentAsync(output, header, marker, adobe, token).ConfigureAwait(false);
                    break;
                case 0xda:
                    if (!sized || scans == MaxScans)
                    {
                        throw ImageUpload.BadPicture();
                    }

                    if (scans == 0)
                    {
                        await profile.WriteAsync(output, header, token).ConfigureAwait(false);
                    }

                    await WriteSegmentAsync(output, header, marker, payload, token).ConfigureAwait(false);
                    scans++;
                    marker = await CopyScanAsync(input, output, token).ConfigureAwait(false);
                    continue;
                case >= 0xc0 and <= 0xcf and not 0xc8 or 0xdb or 0xdd:
                    await WriteSegmentAsync(output, header, marker, payload, token).ConfigureAwait(false);
                    break;
            }

            marker = await ReadMarkerAsync(input, header, token).ConfigureAwait(false);
        }
    }

    internal static async Task WriteSegmentAsync(Stream output, byte[] header, int marker, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        header[0] = 0xff;
        header[1] = (byte)marker;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)(payload.Length + 2));
        await output.WriteAsync(header, token).ConfigureAwait(false);
        await output.WriteAsync(payload, token).ConfigureAwait(false);
    }

    private static async Task<int> ReadMarkerAsync(PictureInput input, byte[] header, CancellationToken token)
    {
        await input.ReadAsync(header.AsMemory(0, 2), token).ConfigureAwait(false);
        if (header[0] != 0xff)
        {
            throw ImageUpload.BadPicture();
        }

        while (header[1] == 0xff)
        {
            await input.ReadAsync(header.AsMemory(1, 1), token).ConfigureAwait(false);
        }

        return header[1];
    }

    private static async Task<int> CopyScanAsync(PictureInput input, Stream output, CancellationToken token)
    {
        byte[] escaped = [0xff, 0];
        while (true)
        {
            ReadOnlyMemory<byte> unread = await input.PeekAsync(token).ConfigureAwait(false);
            int plain = unread.Span.IndexOf((byte)0xff);
            if (plain != 0)
            {
                int count = plain < 0 ? unread.Length : plain;
                await output.WriteAsync(unread[..count], token).ConfigureAwait(false);
                input.Consume(count);
                continue;
            }

            do
            {
                input.Consume(1);
                unread = await input.PeekAsync(token).ConfigureAwait(false);
            }
            while (unread.Span[0] == 0xff);

            escaped[1] = unread.Span[0];
            input.Consume(1);
            if (escaped[1] is not (0 or >= 0xd0 and <= 0xd7))
            {
                return escaped[1];
            }

            await output.WriteAsync(escaped, token).ConfigureAwait(false);
        }
    }

    private static int ReadOrientation(ReadOnlySpan<byte> segment)
    {
        if (segment.Length < 14 || !segment.StartsWith("Exif\0\0"u8))
        {
            return 0;
        }

        ReadOnlySpan<byte> tiff = segment[6..];
        bool littleEndian = tiff.StartsWith("II*\0"u8);
        if (!littleEndian && !tiff.StartsWith("MM\0*"u8))
        {
            return 0;
        }

        uint offset = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) :
            BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (offset < 8 || offset > tiff.Length - 2)
        {
            return 0;
        }

        int ReadShort(ReadOnlySpan<byte> bytes) => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) :
            BinaryPrimitives.ReadUInt16BigEndian(bytes);

        ReadOnlySpan<byte> table = tiff[(int)offset..];
        int count = ReadShort(table);
        for (int index = 0; index < count && 2 + index * 12 + 12 <= table.Length; index++)
        {
            ReadOnlySpan<byte> entry = table.Slice(2 + index * 12, 12);
            if (ReadShort(entry) == 0x112 && ReadShort(entry[2..]) == 3 &&
                ReadShort(entry[4..]) == (littleEndian ? 1 : 0) && ReadShort(entry[6..]) == (littleEndian ? 0 : 1))
            {
                return ReadShort(entry[8..]);
            }
        }

        return 0;
    }
}
