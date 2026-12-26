using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.Runtime;

public static class WebTestAnswer
{
    private const string ProblemType = "about:blank#";

    public static string Make(int status, IEnumerable<KeyValuePair<string, string>> headers, string text)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(text);
        var lines = new StringBuilder();
        foreach ((string name, string value) in headers)
        {
            lines.Append(name).Append(':').Append(value).Append('\n');
        }

        return string.Create(CultureInfo.InvariantCulture, $"{status}\n{lines.Length}\n{lines}{text}");
    }

    public static long StatusOf(string answer) => Read(answer).Status;

    public static string TextOf(string answer) => Read(answer).Text;

    public static string HeadersOf(string answer) => Read(answer).Headers;

    public static string Header(string headers, string name)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(name);
        foreach (string line in headers.Split('\n'))
        {
            int end = line.IndexOf(':', StringComparison.Ordinal);
            if (end > 0 && line.AsSpan(0, end).Equals(name.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return CallAnswer.Make(CallAnswer.Answered, line[(end + 1)..]);
            }
        }

        return CallAnswer.Make(CallAnswer.NotSent, string.Empty);
    }

    public static string Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using var document = JsonDocument.Parse(text);
            return Shown(document.RootElement) ?? text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string? Shown(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object
            || !answer.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String || !type.GetString()!.StartsWith(ProblemType, StringComparison.Ordinal)
            || !answer.TryGetProperty("title", out JsonElement title) || title.ValueKind != JsonValueKind.String
            || !answer.TryGetProperty("status", out JsonElement status) || !status.TryGetInt32(out int number)
            || !answer.TryGetProperty("problems", out JsonElement problems) || problems.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("status", number);
            json.WriteString("title", title.GetString());
            json.WriteStartArray("problems");
            foreach (JsonElement problem in problems.EnumerateArray())
            {
                json.WriteStartObject();
                json.WriteString("place", Part(problem, "place"));
                json.WriteString("text", Part(problem, "message"));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Part(JsonElement problem, string name) =>
        problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty(name, out JsonElement part) && part.ValueKind == JsonValueKind.String ? part.GetString()! : string.Empty;

    private static (long Status, string Headers, string Text) Read(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        int first = answer.IndexOf('\n', StringComparison.Ordinal);
        int second = answer.IndexOf('\n', first + 1);
        long status = long.Parse(answer.AsSpan(0, first), NumberStyles.None, CultureInfo.InvariantCulture);
        int length = int.Parse(answer.AsSpan(first + 1, second - first - 1), NumberStyles.None, CultureInfo.InvariantCulture);
        return (status, answer.Substring(second + 1, length), answer[(second + 1 + length)..]);
    }
}
