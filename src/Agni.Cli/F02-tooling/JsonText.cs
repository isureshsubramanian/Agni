using System.Text.Json;

namespace Agni.Cli;

internal static class JsonText
{
    private const int Piece = 1 << 20;

    public static void WriteLong(Utf8JsonWriter writer, string name, string value)
    {
        if (value.Length <= Piece)
        {
            writer.WriteString(name, value);
            return;
        }

        writer.WritePropertyName(name);
        int start = 0;
        while (start < value.Length)
        {
            int length = Math.Min(Piece, value.Length - start);
            if (start + length < value.Length && char.IsHighSurrogate(value[start + length - 1]))
            {
                length--;
            }

            bool last = start + length == value.Length;
            writer.WriteStringValueSegment(value.AsSpan(start, length), last);
            start += length;
        }
    }
}
