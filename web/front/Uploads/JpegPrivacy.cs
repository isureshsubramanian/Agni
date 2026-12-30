namespace AgniWeb.Front;

internal static class JpegPrivacy
{
    internal static byte[]? Clean(ReadOnlySpan<byte> source, long maxPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxPixels <= 0 || source.Length < 4 || source[0] != 0xFF || source[1] != 0xD8) return null;
        var output = new byte[source.Length];
        (output[0], output[1]) = (0xFF, 0xD8);
        int position = 2, written = 2, restart = 0, seen = 0;
        var (progressive, adobeRgb) = (false, false);
        byte[] ids = [];
        while (position < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source[position] != 0xFF) return null;
            while (position < source.Length && source[position] == 0xFF) { cancellationToken.ThrowIfCancellationRequested(); position++; }
            if (position >= source.Length) return null;
            var marker = source[position++];
            if (marker == 0xD9)
            {
                if (position != source.Length || seen == 0 || seen != (1 << ids.Length) - 1 || (ids.Length == 3 && adobeRgb)) return null;
                (output[written], output[written + 1]) = (0xFF, 0xD9);
                return output.AsSpan(0, written + 2).ToArray();
            }
            if (source.Length - position < 2) return null;
            var length = (source[position] << 8) | source[position + 1];
            if (length < 2 || length > source.Length - position) return null;
            var segment = source.Slice(position, length);
            var payload = segment[2..];
            position += length;
            if (marker == 0xEE && payload.Length >= 12 && payload.StartsWith("Adobe"u8)) adobeRgb |= payload[11] == 0;
            if (marker is (>= 0xE0 and <= 0xEF) or 0xFE) continue;
            var valid = marker switch
            {
                0xDB or 0xC4 => ValidTables(payload, marker == 0xC4, cancellationToken),
                0xDD => payload.Length == 2,
                0xC0 or 0xC1 or 0xC2 => ids.Length == 0 && ValidFrame(payload, maxPixels),
                0xDA => ValidScan(payload, ids, progressive, ref seen),
                _ => false
            };
            if (!valid) return null;
            if (marker == 0xDD) restart = (payload[0] << 8) | payload[1];
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                progressive = marker == 0xC2;
                ids = payload[5] == 1 ? [payload[6]] : [payload[6], payload[9], payload[12]];
                if (ids is [82, 71, 66]) return null;
            }
            (output[written], output[written + 1]) = (0xFF, marker);
            segment.CopyTo(output.AsSpan(written + 2));
            written += length + 2;
            if (marker == 0xDA && !CopyScan(source, output, restart, ref position, ref written, cancellationToken)) return null;
        }
        return null;
    }
    private static bool ValidTables(ReadOnlySpan<byte> data, bool huffman, CancellationToken cancellationToken)
    {
        if (data.IsEmpty) return false;
        while (!data.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data[0] >> 4 > 1 || (data[0] & 15) > 3 || (huffman && data.Length < 17)) return false;
            var size = huffman ? 17 : 1 + 64 * ((data[0] >> 4) + 1);
            if (huffman) foreach (var count in data.Slice(1, 16)) size += count;
            if (size > data.Length || (huffman && size > 273)) return false;
            data = data[size..];
        }
        return true;
    }
    private static bool ValidFrame(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (data.Length < 9 || data[0] != 8 || data[5] is not (1 or 3) || data.Length != 6 + 3 * data[5]) return false;
        int height = (data[1] << 8) | data[2], width = (data[3] << 8) | data[4];
        if (height == 0 || width == 0 || width > maxPixels / height) return false;
        for (var i = 6; i < data.Length; i += 3)
            if (data[i + 1] >> 4 is < 1 or > 4 || (data[i + 1] & 15) is < 1 or > 4 || data[i + 2] > 3) return false;
        return true;
    }
    private static bool ValidScan(ReadOnlySpan<byte> data, byte[] ids, bool progressive, ref int seen)
    {
        if (data.IsEmpty || data[0] == 0 || data[0] > ids.Length || data.Length != 4 + 2 * data[0]) return false;
        for (int i = 0, previous = -1; i < data[0]; i++)
        {
            var index = Array.IndexOf(ids, data[1 + 2 * i]);
            if (index <= previous || data[2 + 2 * i] >> 4 > 3 || (data[2 + 2 * i] & 15) > 3) return false;
            (previous, seen) = (index, seen | (1 << index));
        }
        int first = data[^3], last = data[^2], shift = data[^1];
        if (!progressive) return first == 0 && last == 63 && shift == 0;
        return last <= 63 && shift >> 4 <= 13 && (shift & 15) <= 13 && (first == 0 ? last == 0 : first <= last && data[0] == 1);
    }
    private static bool CopyScan(ReadOnlySpan<byte> source, byte[] output, int restart, ref int position, ref int written, CancellationToken cancellationToken)
    {
        for (int start = position, expected = 0; ;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = source[position..].IndexOf((byte)0xFF);
            if (run < 0) return false;
            source.Slice(position, run).CopyTo(output.AsSpan(written));
            (position, written) = (position + run, written + run);
            var next = position + 1;
            while (next < source.Length && source[next] == 0xFF) { cancellationToken.ThrowIfCancellationRequested(); next++; }
            if (next >= source.Length) return false;
            var code = source[next];
            if (code is not (0 or (>= 0xD0 and <= 0xD7))) return position > start;
            if (code == 0 ? next != position + 1 : restart == 0 || code != 0xD0 + expected) return false;
            if (code != 0) expected = (expected + 1) & 7;
            (output[written], output[written + 1]) = (0xFF, code);
            (position, written) = (next + 1, written + 2);
        }
    }
}
