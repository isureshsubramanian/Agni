using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Agni.Runtime;

public sealed record ProgramLogLine(string Message, string? RequestNumber, string? Route, IReadOnlyList<KeyValuePair<string, string>> Values)
{
    public const string Kind = "log";

    public const int MostValueLength = 256;

    public static ProgramLogLine Of(string message, IReadOnlyList<string> pairs, string? requestNumber, string? route)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(pairs);
        var values = new List<KeyValuePair<string, string>>();
        for (int i = 0; i + 1 < pairs.Count; i += 2)
        {
            values.Add(new(Clean(pairs[i]), Clean(pairs[i + 1])));
        }

        return new ProgramLogLine(Clean(message), requestNumber, route, values);
    }

    public void WriteFields(Utf8JsonWriter json)
    {
        ArgumentNullException.ThrowIfNull(json);
        json.WriteString("message", Message);
        if (RequestNumber is not null)
        {
            json.WriteString("requestNumber", RequestNumber);
        }

        if (Route is not null)
        {
            json.WriteString("route", Route);
        }

        json.WriteStartObject("values");
        foreach ((string name, string value) in Values)
        {
            json.WriteString(name, value);
        }

        json.WriteEndObject();
    }

    public string ToJson(DateTimeOffset time)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("time", time.UtcDateTime);
            json.WriteString("kind", Kind);
            WriteFields(json);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var clean = new StringBuilder(Math.Min(text.Length, MostValueLength));
        for (int at = 0; at < text.Length && clean.Length < MostValueLength; at++)
        {
            char letter = text[at];
            if (char.IsHighSurrogate(letter) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
            {
                if (clean.Length + 2 > MostValueLength)
                {
                    break;
                }

                clean.Append(letter).Append(text[at + 1]);
                at++;
                continue;
            }

            clean.Append(char.IsSurrogate(letter) ? '\uFFFD' : char.IsControl(letter) || letter is '\u2028' or '\u2029' ? ' ' : letter);
        }

        return clean.ToString();
    }
}
