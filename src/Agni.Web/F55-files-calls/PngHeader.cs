using System.Buffers.Binary;

namespace Agni.Web;

internal sealed class PngHeader
{
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly int colour;
    private int paletteEntries;

    internal PngHeader(ReadOnlySpan<byte> payload)
    {
        colour = payload[9];
        if (colour is not (0 or 2 or 3 or 4 or 6) || payload[8] is not (1 or 2 or 4 or 8 or 16) ||
            payload[10] != 0 || payload[11] != 0 || payload[12] > 1)
        {
            throw ImageUpload.BadPicture();
        }

        ImageUpload.CheckDimensions(BinaryPrimitives.ReadUInt32BigEndian(payload), BinaryPrimitives.ReadUInt32BigEndian(payload[4..]));
    }

    internal bool Animated => seen.Contains("acTL");

    internal bool Accepts(string kind, int size)
    {
        bool fits = kind switch
        {
            "PLTE" => colour is 2 or 3 or 6 && size is >= 3 and <= 768 && size % 3 == 0,
            "tRNS" => colour switch
            {
                0 => size == 2,
                2 => size == 6,
                3 => size >= 1 && size <= paletteEntries,
                _ => false,
            },
            "gAMA" => size == 4,
            "cHRM" => size == 32,
            "sRGB" => size == 1,
            "sBIT" => size == colour switch { 0 => 1, 4 => 2, 6 => 4, _ => 3 },
            "bKGD" => size == colour switch { 3 => 1, 0 or 4 => 2, _ => 6 },
            "pHYs" => size == 9,
            "acTL" => size == 8,
            _ => false,
        };
        if (kind == "PLTE")
        {
            paletteEntries = size / 3;
        }

        return fits && seen.Add(kind);
    }
}
