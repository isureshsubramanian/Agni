using System.Buffers.Binary;

namespace AgniWeb.Front;

internal static partial class FileKinds
{
    private static async Task<bool> PngAsync(Reader reader, CancellationToken cancellationToken)
    {
        await reader.SkipAsync(8, cancellationToken);
        bool header = false;
        bool data = false;
        bool afterData = false;
        bool palette = false;
        int color = -1;
        while (true)
        {
            ReadOnlyMemory<byte> chunk = await reader.TakeAsync(8, cancellationToken);
            uint length = Big(chunk.Span);
            uint name = Big(chunk.Span[4..]);
            if ((!header && name != 0x49484452) || length > int.MaxValue)
            {
                return false;
            }

            uint crc = Crc(uint.MaxValue, chunk.Span[4..]);
            switch (name)
            {
                case 0x49484452:
                    if (header || length != 13)
                    {
                        return false;
                    }

                    ReadOnlyMemory<byte> details = await reader.TakeAsync(13, cancellationToken);
                    if (Big(details.Span) is 0 or > int.MaxValue || Big(details.Span[4..]) is 0 or > int.MaxValue
                        || details.Span[10] != 0 || details.Span[11] != 0 || details.Span[12] > 1)
                    {
                        return false;
                    }

                    color = details.Span[9];
                    int depth = details.Span[8];
                    if (color switch
                    {
                        0 => depth is not (1 or 2 or 4 or 8 or 16),
                        2 or 4 or 6 => depth is not (8 or 16),
                        3 => depth is not (1 or 2 or 4 or 8),
                        _ => true
                    })
                    {
                        return false;
                    }

                    crc = Crc(crc, details.Span);
                    header = true;
                    length = 0;
                    break;
                case 0x504c5445:
                    if (palette || data || color is 0 or 4 || length is 0 or > 768 || length % 3 != 0)
                    {
                        return false;
                    }

                    palette = true;
                    break;
                case 0x49444154:
                    if (afterData || (color == 3 && !palette))
                    {
                        return false;
                    }

                    data |= length > 0;
                    break;
                case 0x49454e44:
                    return data && length == 0 && Big((await reader.TakeAsync(4, cancellationToken)).Span) == ~crc;
                default:
                    if ((name & 0x20000000) == 0 || !AsciiChunk(name))
                    {
                        return false;
                    }

                    afterData |= data;
                    break;
            }

            while (length > 0)
            {
                int part = (int)Math.Min(8192, length);
                crc = Crc(crc, (await reader.TakeAsync(part, cancellationToken)).Span);
                length -= (uint)part;
            }

            if (Big((await reader.TakeAsync(4, cancellationToken)).Span) != ~crc)
            {
                return false;
            }
        }
    }

    private static bool AsciiChunk(uint name) =>
        char.IsAsciiLetter((char)(name >> 24)) && char.IsAsciiLetter((char)((name >> 16) & 255))
        && char.IsAsciiLetterUpper((char)((name >> 8) & 255)) && char.IsAsciiLetter((char)(name & 255));

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value >> 1) ^ ((value & 1) == 0 ? 0U : 0xedb88320U);
            }

            table[i] = value;
        }

        return table;
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            crc = (crc >> 8) ^ CrcTable[(crc ^ value) & 255];
        }

        return crc;
    }

    private static async Task<bool> GifAsync(Reader reader, CancellationToken cancellationToken)
    {
        await reader.SkipAsync(6, cancellationToken);
        ReadOnlyMemory<byte> screen = await reader.TakeAsync(7, cancellationToken);
        if (BinaryPrimitives.ReadUInt16LittleEndian(screen.Span) == 0
            || BinaryPrimitives.ReadUInt16LittleEndian(screen.Span[2..]) == 0)
        {
            return false;
        }

        int flags = screen.Span[4];
        bool global = (flags & 128) != 0;
        if (global)
        {
            await reader.SkipAsync(3 << ((flags & 7) + 1), cancellationToken);
        }

        bool image = false;
        while (true)
        {
            switch (await reader.ByteAsync(cancellationToken))
            {
                case 0x3b:
                    return image;
                case 0x21:
                    int label = await reader.ByteAsync(cancellationToken);
                    if (label == 0xf9)
                    {
                        if (await reader.ByteAsync(cancellationToken) != 4)
                        {
                            return false;
                        }

                        await reader.SkipAsync(4, cancellationToken);
                        if (await reader.ByteAsync(cancellationToken) != 0)
                        {
                            return false;
                        }
                    }
                    else if (label is 0xfe or 0xff or 0x01)
                    {
                        if (label != 0xfe)
                        {
                            int size = label == 0xff ? 11 : 12;
                            if (await reader.ByteAsync(cancellationToken) != size)
                            {
                                return false;
                            }

                            await reader.SkipAsync(size, cancellationToken);
                        }

                        await GifBlocksAsync(reader, cancellationToken);
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 0x2c:
                    ReadOnlyMemory<byte> frame = await reader.TakeAsync(9, cancellationToken);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[4..]) == 0
                        || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[6..]) == 0)
                    {
                        return false;
                    }

                    flags = frame.Span[8];
                    if ((flags & 128) != 0)
                    {
                        await reader.SkipAsync(3 << ((flags & 7) + 1), cancellationToken);
                    }
                    else if (!global)
                    {
                        return false;
                    }

                    if (await reader.ByteAsync(cancellationToken) is < 2 or > 8
                        || !await GifBlocksAsync(reader, cancellationToken))
                    {
                        return false;
                    }

                    image = true;
                    break;
                default:
                    return false;
            }
        }
    }

    private static async Task<bool> GifBlocksAsync(Reader reader, CancellationToken cancellationToken)
    {
        bool any = false;
        int count;
        while ((count = await reader.ByteAsync(cancellationToken)) != 0)
        {
            await reader.SkipAsync(count, cancellationToken);
            any = true;
        }

        return any;
    }

    private static async Task<bool> JpegAsync(Reader reader, CancellationToken cancellationToken)
    {
        await reader.SkipAsync(2, cancellationToken);
        bool frame = false;
        bool scan = false;
        bool entropy = false;
        bool pixels = false;
        while (true)
        {
            int marker = await reader.ByteAsync(cancellationToken);
            if (marker != 255)
            {
                if (!entropy)
                {
                    return false;
                }

                pixels = true;
                continue;
            }

            do
            {
                marker = await reader.ByteAsync(cancellationToken);
            }
            while (marker == 255);

            if (entropy && marker is 0 or (>= 0xd0 and <= 0xd7))
            {
                pixels |= marker == 0;
                continue;
            }

            entropy = false;
            if (marker == 0xd9)
            {
                return scan && pixels;
            }

            if (marker is not (0xc0 or 0xc1 or 0xc2 or 0xc4 or 0xda or 0xdb or 0xdd or 0xfe or (>= 0xe0 and <= 0xef)))
            {
                return false;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian((await reader.TakeAsync(2, cancellationToken)).Span);
            if (length < 2)
            {
                return false;
            }

            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (frame || length < 11)
                {
                    return false;
                }

                ReadOnlyMemory<byte> size = await reader.TakeAsync(6, cancellationToken);
                int components = size.Span[5];
                if (size.Span[0] != 8 || components is < 1 or > 4 || length != 8 + 3 * components
                    || BinaryPrimitives.ReadUInt16BigEndian(size.Span[1..]) == 0
                    || BinaryPrimitives.ReadUInt16BigEndian(size.Span[3..]) == 0)
                {
                    return false;
                }

                length -= 6;
                frame = true;
            }

            if (marker == 0xda)
            {
                if (!frame || length < 8)
                {
                    return false;
                }

                int components = await reader.ByteAsync(cancellationToken);
                if (components is < 1 or > 4 || length != 6 + 2 * components)
                {
                    return false;
                }

                length--;
                entropy = scan = true;
            }

            await reader.SkipAsync(length - 2, cancellationToken);
        }
    }

    private static async Task<bool> WebpAsync(Reader reader, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> riff = await reader.TakeAsync(12, cancellationToken);
        long size = Little(riff.Span[4..]);
        ReadOnlyMemory<byte> chunk = await reader.TakeAsync(8, cancellationToken);
        long length = Little(chunk.Span[4..]);
        int pad = (int)(length & 1);
        if (size != 12 + length + pad)
        {
            return false;
        }

        if (chunk.Span.StartsWith("VP8L"u8) && length > 5)
        {
            ReadOnlyMemory<byte> frame = await reader.TakeAsync(5, cancellationToken);
            if (frame.Span[0] != 0x2f || (frame.Span[4] & 0xe0) != 0)
            {
                return false;
            }

            length -= 5;
        }
        else if (chunk.Span.StartsWith("VP8 "u8) && length > 10)
        {
            ReadOnlyMemory<byte> frame = await reader.TakeAsync(10, cancellationToken);
            int flags = frame.Span[0] | (frame.Span[1] << 8) | (frame.Span[2] << 16);
            if ((flags & 1) != 0 || (flags >> 5) > length - 10 || !frame.Span.Slice(3, 3).SequenceEqual(new byte[] { 0x9d, 1, 0x2a })
                || (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[6..]) & 0x3fff) == 0
                || (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[8..]) & 0x3fff) == 0)
            {
                return false;
            }

            length -= 10;
        }
        else
        {
            return false;
        }

        await reader.SkipAsync(length, cancellationToken);
        return pad == 0 || await reader.ByteAsync(cancellationToken) == 0;
    }
}
