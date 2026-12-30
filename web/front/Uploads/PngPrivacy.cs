using System.Buffers.Binary;

namespace AgniWeb.Front;

internal static class PngPrivacy
{
    private const uint Ihdr = 0x49484452, Plte = 0x504C5445, Trns = 0x74524E53, Idat = 0x49444154;
    private const uint Iend = 0x49454E44, Actl = 0x6163544C, Fctl = 0x6663544C, Fdat = 0x66644154;

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    internal static byte[]? Clean(ReadOnlySpan<byte> source, long maxPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxPixels <= 0 || !source.StartsWith(Signature)) return null;

        using var output = new MemoryStream(source.Length);
        output.Write(Signature);
        int offset = Signature.Length, paletteEntries = 0;
        byte depth = 0, color = 0;
        bool header = false, transparency = false, imageStarted = false, imageEnded = false, imageData = false;

        while (source.Length - offset >= 12)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rest = source[offset..];
            var declared = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (declared > (uint)(rest.Length - 12)) return null;
            var length = (int)declared;
            var name = rest.Slice(4, 4);
            foreach (var letter in name)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!char.IsAsciiLetter((char)letter)) return null;
            }

            var type = BinaryPrimitives.ReadUInt32BigEndian(name);
            var data = rest.Slice(8, length);
            var chunk = rest[..(length + 12)];
            offset += chunk.Length;
            if (header == (type == Ihdr)) return null;
            if (imageStarted && type != Idat) imageEnded = true;

            switch (type)
            {
                case Ihdr:
                    if (!IsValidHeader(data, maxPixels)) return null;
                    (depth, color, header) = (data[8], data[9], true);
                    break;
                case Plte:
                    if (imageStarted || transparency || paletteEntries != 0 || color is 0 or 4) return null;
                    if (length is 0 or > 768 || length % 3 != 0) return null;
                    paletteEntries = length / 3;
                    if (color == 3 && paletteEntries > 1 << depth) return null;
                    break;
                case Trns:
                    if (imageStarted || transparency || !IsValidTransparency(color, length, paletteEntries)) return null;
                    transparency = true;
                    break;
                case Idat:
                    if (imageEnded || (color == 3 && paletteEntries == 0)) return null;
                    imageStarted = true;
                    imageData |= length > 0;
                    break;
                case Iend:
                    if (length != 0 || !imageData || offset != source.Length) return null;
                    output.Write(chunk);
                    return output.ToArray();
                case Actl or Fctl or Fdat:
                    return null;
                default:
                    if (char.IsAsciiLetterUpper((char)name[0])) return null;
                    continue;
            }

            output.Write(chunk);
        }

        return null;
    }

    private static bool IsValidHeader(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (data.Length != 13) return false;
        var width = BinaryPrimitives.ReadUInt32BigEndian(data);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || width > maxPixels / height) return false;
        var validFormat = (data[9], data[8]) is (0, 1 or 2 or 4 or 8 or 16) or (3, 1 or 2 or 4 or 8) or (2 or 4 or 6, 8 or 16);
        return validFormat && data[10] == 0 && data[11] == 0 && data[12] <= 1;
    }

    private static bool IsValidTransparency(byte color, int length, int paletteEntries) =>
        color switch { 0 => length == 2, 2 => length == 6, 3 => length > 0 && length <= paletteEntries, _ => false };
}
