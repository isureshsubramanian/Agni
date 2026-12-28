using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgniWatch;

internal sealed record LogLine(DateTimeOffset Time, EventKind Kind, string Request, string Who, string From,
    string Address, int Status, long Milliseconds, string Detail)
{
    public static LogLine FromEvent(Happening happening, DateTimeOffset time) =>
        new(time, happening.Kind with { Meaning = LogText.Clean(happening.Kind.Meaning) },
            LogText.Clean(happening.Request), LogText.Clean(happening.Who), LogText.Clean(happening.From),
            LogText.Clean(happening.Address), happening.Status, happening.Milliseconds, LogText.Clean(happening.Detail));

    public (byte[] Bytes, byte[] Chain) Encode(ArrayBufferWriter<byte> line, string version, long number, byte[] previous, long? times)
    {
        line.Clear();
        using (Utf8JsonWriter json = new(line))
        {
            json.WriteStartObject();
            json.WriteString("time", Time.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            json.WriteString("event", EventCode(Kind));
            json.WriteString("weight", Kind.Weight.ToString());
            json.WriteString("meaning", Kind.Meaning);
            json.WriteString("request", Request);
            json.WriteString("who", Who);
            json.WriteString("from", From);
            json.WriteString("address", Address);
            json.WriteNumber("status", Status);
            json.WriteNumber("ms", Milliseconds);
            json.WriteString("detail", Detail);
            json.WriteString("version", version);
            json.WriteNumber("n", number);
            if (times is long count)
            {
                json.WriteNumber("times", count);
            }

            json.WriteEndObject();
        }

        ReadOnlySpan<byte> body = line.WrittenSpan;
        byte[] chain = LogChain.Hash(previous, body[..^1]);
        byte[] hex = Encoding.ASCII.GetBytes(Convert.ToHexString(chain));
        byte[] result = new byte[body.Length - 1 + LogChain.ChainField.Length + hex.Length + 3];
        Span<byte> tail = result.AsSpan(body.Length - 1);
        body[..^1].CopyTo(result);
        LogChain.ChainField.CopyTo(tail);
        hex.CopyTo(tail[LogChain.ChainField.Length..]);
        "\"}\n"u8.CopyTo(result.AsSpan(result.Length - 3));
        return (result, chain);
    }

    public static string EventCode(EventKind kind) =>
        string.Create(CultureInfo.InvariantCulture, $"WEB-{kind.Number:0000}");
}
