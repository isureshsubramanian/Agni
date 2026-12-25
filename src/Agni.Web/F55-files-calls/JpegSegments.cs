namespace Agni.Web;

internal static class JpegSegments
{
    internal static bool IsExact(int marker, ReadOnlySpan<byte> payload) => marker switch
    {
        0xdb => AreQuantizationTables(payload),
        0xc4 => AreHuffmanTables(payload),
        0xcc => AreArithmeticConditions(payload),
        0xdd => payload.Length == 2,
        0xda => payload.Length >= 1 && payload[0] is >= 1 and <= 4 && payload.Length == 4 + (2 * payload[0]),
        >= 0xc0 and <= 0xcf and not 0xc8 => payload.Length >= 6 && payload[5] >= 1 && payload.Length == 6 + (3 * payload[5]),
        _ => true,
    };

    private static bool AreQuantizationTables(ReadOnlySpan<byte> payload)
    {
        bool any = false;
        while (payload.Length > 0)
        {
            int size = payload[0] >> 4 == 0 ? 65 : 129;
            if (payload[0] >> 4 > 1 || (payload[0] & 15) > 3 || payload.Length < size)
            {
                return false;
            }

            payload = payload[size..];
            any = true;
        }

        return any;
    }

    private static bool AreHuffmanTables(ReadOnlySpan<byte> payload)
    {
        bool any = false;
        while (payload.Length > 0)
        {
            if (payload[0] >> 4 > 1 || (payload[0] & 15) > 3 || payload.Length < 17)
            {
                return false;
            }

            int values = 0;
            foreach (byte count in payload[1..17])
            {
                values += count;
            }

            if (values > 256 || payload.Length < 17 + values)
            {
                return false;
            }

            payload = payload[(17 + values)..];
            any = true;
        }

        return any;
    }

    private static bool AreArithmeticConditions(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < 2 or > 16 || payload.Length % 2 != 0)
        {
            return false;
        }

        for (int index = 0; index < payload.Length; index += 2)
        {
            if (payload[index] >> 4 > 1 || (payload[index] & 15) > 3)
            {
                return false;
            }
        }

        return true;
    }
}
