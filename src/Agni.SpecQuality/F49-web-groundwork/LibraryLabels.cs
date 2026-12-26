using System.Text.Json;
using Agni.Semantics;

namespace Agni.SpecQuality;

public static class LibraryLabels
{
    public const string ResourceName = "Agni.Touches.json";

    private const string PrintsField = "prints";

    private const int FormatVersion = 1;

    public static IEnumerable<(string Name, FunctionLabels? Labels)> Of(LibraryContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return contract.Functions.Select(static f => (f.Name, f.Labels))
            .Concat(contract.Interfaces.SelectMany(static i => i.Members.Select(f => (MemberName(i, f), f.Labels))))
            .Concat(contract.Types.SelectMany(static t => t.Provides.Select(f => (ProvidedName(t, f), f.Labels))));
    }

    public static byte[] Write(LibraryContract contract)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            Write(writer, contract);
            if (contract.Prints is { } prints)
            {
                writer.WriteStartArray(PrintsField);
                foreach (string name in prints)
                {
                    writer.WriteStringValue(name);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    public static void Write(Utf8JsonWriter writer, LibraryContract contract)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject(LabelSheet.Field);
        foreach (var same in Of(contract).GroupBy(static f => f.Name, StringComparer.Ordinal).Where(static g => g.All(static f => f.Labels is not null)))
        {
            writer.WriteStartArray(same.Key);
            foreach (string label in FunctionLabelNames.Names(same.Aggregate(FunctionLabels.None, static (all, f) => all | f.Labels!.Value)))
            {
                writer.WriteStringValue(label);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    public static LibraryContract Join(LibraryContract contract, ReadOnlyMemory<byte> stored)
    {
        ArgumentNullException.ThrowIfNull(contract);
        Dictionary<string, FunctionLabels> labels = Read(stored, out IReadOnlyList<string>? prints);
        return contract with
        {
            Prints = prints,
            Functions = [.. contract.Functions.Select(f => With(f, f.Name))],
            Interfaces = [.. contract.Interfaces.Select(i => i with { Members = [.. i.Members.Select(f => With(f, MemberName(i, f)))] })],
            Types = [.. contract.Types.Select(t => t with { Provides = [.. t.Provides.Select(f => With(f, ProvidedName(t, f)))] })],
        };

        LibraryFunction With(LibraryFunction function, string name) =>
            function with { Labels = labels.TryGetValue(name, out FunctionLabels found) ? found : null };
    }

    private static Dictionary<string, FunctionLabels> Read(ReadOnlyMemory<byte> stored, out IReadOnlyList<string>? prints)
    {
        prints = null;
        var labels = new Dictionary<string, FunctionLabels>(StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(stored, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("formatVersion", out JsonElement version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int number) || number != FormatVersion
                || !root.TryGetProperty(LabelSheet.Field, out JsonElement functions) || functions.ValueKind != JsonValueKind.Object)
            {
                return labels;
            }

            if (root.TryGetProperty(PrintsField, out JsonElement printing) && printing.ValueKind == JsonValueKind.Array)
            {
                prints = [.. printing.EnumerateArray().Where(static name => name.ValueKind == JsonValueKind.String).Select(static name => name.GetString()!)];
            }

            foreach (JsonProperty function in functions.EnumerateObject().Where(static f => f.Value.ValueKind == JsonValueKind.Array))
            {
                labels[function.Name] = function.Value.EnumerateArray().Aggregate(FunctionLabels.None, static (all, item) =>
                    all | (item.ValueKind == JsonValueKind.String ? FunctionLabelNames.Parse(item.GetString()) : null) ?? FunctionLabels.Everything);
            }

            return labels;
        }
        catch (JsonException)
        {
            return new Dictionary<string, FunctionLabels>(StringComparer.Ordinal);
        }
    }

    private static string MemberName(LibraryInterface iface, LibraryFunction member) => iface.Name + " member " + member.Name;

    private static string ProvidedName(LibraryType type, LibraryFunction provided) => type.Name + " provides " + provided.Name;
}
