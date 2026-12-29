using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace AgniWeb.Front;

internal sealed record DataResult(string Clean, Refusal? Refusal);

internal static class DataCheck
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonWriterOptions Written = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static Refusal? JudgeType(HttpRequest request)
    {
        bool hasBody = request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? (request.ContentLength > 0 || request.Headers.ContainsKey(HeaderNames.TransferEncoding));
        if (!hasBody || IsJson(request.ContentType))
        {
            return null;
        }

        return new Refusal(415, "Send the data as UTF-8 JSON.", Events.WrongData, "content type", CloseConnection: true);
    }

    private static bool IsJson(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? type)
            || !type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return type.Parameters.Count == 0
            || (type.Parameters.Count == 1 && HeaderUtilities.RemoveQuotes(type.Charset).Equals("utf-8", StringComparison.OrdinalIgnoreCase));
    }

    internal static DataResult CheckNumber(string path, Field key)
    {
        if (!AddressBook.TryNumber(path, out long number) || number < key.Least || number > key.Most)
        {
            return new DataResult("", new Refusal(422, "The record number is outside the allowed range.", Events.WrongData, "record number"));
        }

        return new DataResult(string.Create(CultureInfo.InvariantCulture, $"{{\"{key.Name}\":{number}}}"), null);
    }

    public static DataResult CheckTaken(ReadOnlyMemory<byte> body, IReadOnlyList<Field> fields)
    {
        if (fields.Count == 0)
        {
            return body.IsEmpty
                ? new DataResult("", null)
                : new DataResult("", new Refusal(422, "This address takes no data.", Events.WrongData, "unexpected body"));
        }

        Problems problems = new(false);
        try
        {
            _ = Utf8.GetCharCount(body.Span);
            string clean = Read(body.Span, fields, problems);
            return problems.Any
                ? new DataResult("", new Refusal(422, problems.Sentence, Events.WrongData, problems.Detail))
                : new DataResult(clean, null);
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            return new DataResult("", new Refusal(400, "Send one valid JSON object.", Events.WrongData, "broken JSON"));
        }
    }

    public static (string Clean, bool Right, string Detail) CheckGiven(string answer, IReadOnlyList<Field> fields)
    {
        if (fields.Count == 0)
        {
            return ("", true, answer.Length == 0 ? "" : "an answer text that no field declares");
        }

        Problems problems = new(true);
        try
        {
            string clean = Read(Utf8.GetBytes(answer), fields, problems);
            return (clean, !problems.Any, problems.Detail);
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException)
        {
            return ("", false, "broken answer JSON");
        }
    }

    private static string Read(ReadOnlySpan<byte> input, IReadOnlyList<Field> fields, Problems problems)
    {
        Utf8JsonReader reader = new(input, new JsonReaderOptions { MaxDepth = 32 });
        if (!reader.Read())
        {
            throw new JsonException();
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            SkipValue(ref reader);
            problems.ExpectObject();
            RequireEnd(ref reader);
            return "";
        }

        Dictionary<string, int> positions = new(fields.Count, StringComparer.Ordinal);
        for (int i = 0; i < fields.Count; i++)
        {
            positions.Add(fields[i].Name, i);
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        object?[] values = new object?[fields.Count];
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string name = ReadString(ref reader);
            Field? field = positions.TryGetValue(name, out int position) ? fields[position] : null;
            if (!seen.Add(name))
            {
                problems.Add(name, field, "doubled");
            }

            if (!reader.Read())
            {
                throw new JsonException();
            }

            if (field is null)
            {
                problems.Add(name, null, "unknown", extra: true);
                SkipValue(ref reader);
            }
            else
            {
                values[position] = ReadValue(ref reader, field);
                if (values[position] is null)
                {
                    problems.Add(name, field, "wrong");
                }
            }
        }

        if (reader.TokenType != JsonTokenType.EndObject)
        {
            throw new JsonException();
        }

        RequireEnd(ref reader);
        foreach (Field field in fields)
        {
            if (!seen.Contains(field.Name))
            {
                problems.Add(field.Name, field, "missing");
            }
        }

        return problems.Any ? "" : Write(fields, values);
    }

    private static void RequireEnd(ref Utf8JsonReader reader)
    {
        if (reader.Read())
        {
            throw new JsonException();
        }
    }

    private static object? ReadValue(ref Utf8JsonReader reader, Field field)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                string text = ReadString(ref reader);
                return field.Kind == Field.TextKind && TextFits(text, field) ? text : null;
            case JsonTokenType.Number:
                return field.Kind == Field.NumberKind && reader.TryGetInt64(out long number)
                    && number >= field.Least && number <= field.Most ? number : null;
            case JsonTokenType.True:
            case JsonTokenType.False:
                return field.Kind == Field.YesNoKind ? reader.GetBoolean() : null;
            default:
                SkipValue(ref reader);
                return null;
        }
    }

    private static bool TextFits(string text, Field field)
    {
        int length = 0;
        foreach (Rune letter in text.EnumerateRunes())
        {
            if ((Rune.IsControl(letter) && letter.Value is not ('\t' or '\n' or '\r')) || IsNoLetter(letter.Value))
            {
                return false;
            }

            length++;
        }

        return length >= field.Least && length <= field.Most;
    }

    private static bool IsNoLetter(int value) => (value & 0xFFFE) == 0xFFFE || value is >= 0xFDD0 and <= 0xFDEF;

    private static string Expected(Field field) => field.Kind switch
    {
        Field.TextKind => string.Create(CultureInfo.InvariantCulture, $" (a text with {field.Least} to {field.Most} letters, without control characters)"),
        Field.YesNoKind => " (true or false)",
        _ when field is { Least: long.MinValue, Most: long.MaxValue } => " (a whole number)",
        _ => string.Create(CultureInfo.InvariantCulture, $" (a whole number from {field.Least} to {field.Most})"),
    };

    private static void SkipValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            _ = ReadString(ref reader);
            return;
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                SkipValue(ref reader);
            }

            return;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return;
        }

        HashSet<string> names = new(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!names.Add(ReadString(ref reader)) || !reader.Read())
            {
                throw new JsonException();
            }

            SkipValue(ref reader);
        }
    }

    private static string ReadString(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw new JsonException();
        }
    }

    private static string Write(IReadOnlyList<Field> fields, object?[] values)
    {
        ArrayBufferWriter<byte> bytes = new();
        using (Utf8JsonWriter writer = new(bytes, Written))
        {
            writer.WriteStartObject();
            for (int i = 0; i < fields.Count; i++)
            {
                string name = fields[i].Name;
                switch (values[i])
                {
                    case string text:
                        writer.WriteString(name, text);
                        break;
                    case long number:
                        writer.WriteNumber(name, number);
                        break;
                    case bool yes:
                        writer.WriteBoolean(name, yes);
                        break;
                    default:
                        throw new InvalidOperationException("A checked field is missing.");
                }
            }

            writer.WriteEndObject();
        }

        return Utf8.GetString(bytes.WrittenSpan);
    }

    private sealed class Problems(bool answer)
    {
        private const int Limit = 20;
        private readonly List<string> visitor = [];
        private readonly List<string> detail = [];

        public bool Any { get; private set; }
        public string Sentence => wrongShape ? "Send a JSON object." : $"Check these fields: {string.Join(", ", visitor)}.";
        public string Detail => string.Join(", ", detail);

        private bool wrongShape;

        public void ExpectObject()
        {
            Any = true;
            wrongShape = true;
            detail.Add("expected an object");
        }

        public void Add(string name, Field? field, string kind, bool extra = false)
        {
            Any |= !answer || !extra;
            if (!answer && visitor.Count < Limit)
            {
                visitor.Add($"{kind} field {CleanName(name)}{(kind == "wrong" && field is not null ? Expected(field) : "")}");
            }

            if (detail.Count < Limit)
            {
                string label = field is { Personal: true } ? "a personal field"
                    : field is null ? "field" : CleanName(name);
                detail.Add($"{kind} {label}");
            }
        }

        private static string CleanName(string name)
        {
            StringBuilder clean = new();
            Span<char> encoded = stackalloc char[2];
            int length = 0;
            foreach (Rune letter in name.EnumerateRunes())
            {
                if (length == 50)
                {
                    break;
                }

                if (Rune.IsLetterOrDigit(letter) || letter.Value is '_' or '-' or '.')
                {
                    clean.Append(encoded[..letter.EncodeToUtf16(encoded)]);
                }
                else
                {
                    clean.Append('_');
                }

                length++;
            }

            return clean.Length == 0 ? "(unnamed)" : clean.ToString();
        }
    }
}
