using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class FormFields
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal FormFields(IReadOnlyList<Field> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        Fields = [.. declared];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (Field field in Fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Name) || !names.Add(field.Name))
            {
                throw new ArgumentException("Each form field needs a distinct name.", nameof(declared));
            }
        }
    }

    internal ImmutableArray<Field> Fields { get; }

    internal DataResult? Check(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Files.Count != 0 || form.Count != Fields.Length)
        {
            return null;
        }

        Dictionary<string, string> values = new(Fields.Length, StringComparer.Ordinal);
        foreach (var (name, entries) in form)
        {
            if (entries.Count != 1 || entries[0] is not { } value || !values.TryAdd(name, value))
            {
                return null;
            }
        }

        if (Fields.IsEmpty)
        {
            return DataCheck.CheckTaken(ReadOnlyMemory<byte>.Empty, Fields);
        }

        ArrayBufferWriter<byte> buffer = new();
        try
        {
            using Utf8JsonWriter writer = new(buffer);
            writer.WriteStartObject();
            foreach (Field field in Fields)
            {
                if (!values.TryGetValue(field.Name, out string? value) || !Write(writer, field, Utf8.GetBytes(value)))
                {
                    return null;
                }
            }

            writer.WriteEndObject();
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException)
        {
            return null;
        }

        return DataCheck.CheckTaken(buffer.WrittenMemory, Fields);
    }

    private static bool Write(Utf8JsonWriter writer, Field field, ReadOnlySpan<byte> value)
    {
        if (field.Kind == Field.TextKind)
        {
            writer.WriteString(field.Name, value);
            return true;
        }

        Utf8JsonReader reader = new(value);
        if (!reader.Read() || reader.ValueSpan.Length != value.Length)
        {
            return false;
        }

        if (field.Kind == Field.NumberKind && reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long number))
        {
            writer.WriteNumber(field.Name, number);
            return true;
        }

        if (field.Kind == Field.YesNoKind && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
        {
            writer.WriteBoolean(field.Name, reader.GetBoolean());
            return true;
        }

        return false;
    }
}
