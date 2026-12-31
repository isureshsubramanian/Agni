using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.SpecQuality;

public sealed record MayUseWord(string Word, IReadOnlyList<string> Parts);

public sealed record MayUseEntry(string Name, string? Version, bool AtLeast, IReadOnlyList<MayUseWord> Words)
{
    public bool IsPackage => Version is not null;

    public string Title => Version is null ? Name : Name + " " + Version;
}

public static class MayUseSheet
{
    public const string Field = "mayUse";

    public const string Anything = "anything";

    private const int ShownParts = 3;

    private const int WrittenParts = 20;

    public static string Reading(MayUseEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string words = entry.Words.Count == 0 ? "nothing" + (entry.AtLeast ? " that Agni can see" : string.Empty)
            : string.Join(", ", entry.Words.Select(static word => word.Word + Parts(word)));
        return entry.AtLeast && entry.Words.Count > 0 && !entry.Words.Any(static word => word.Word == Anything) ? "at least " + words : words;
    }

    private static string Parts(MayUseWord word)
    {
        if (word.Parts.Count == 0)
        {
            return string.Empty;
        }

        string shown = string.Join(", ", word.Parts.Take(ShownParts));
        int more = word.Parts.Count - ShownParts;
        return more > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({shown} and {more} more)") : $" ({shown})";
    }

    public static void WriteText(StringBuilder text, IReadOnlyList<MayUseEntry>? entries, string indent)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (entries is null)
        {
            return;
        }

        if (entries.All(static entry => entry.Words.Count == 0 && !entry.AtLeast))
        {
            text.Append("This program may use: nothing outside itself.\n");
            return;
        }

        text.Append("This program may use:\n");
        foreach (MayUseEntry entry in entries)
        {
            text.Append(indent).Append(entry.Title).Append(": ").Append(Reading(entry)).Append('\n');
        }
    }

    public static void Write(Utf8JsonWriter writer, IReadOnlyList<MayUseEntry>? entries)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (entries is null)
        {
            return;
        }

        writer.WriteStartArray(Field);
        foreach (MayUseEntry entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString(entry.IsPackage ? "package" : "file", entry.Name);
            if (entry.Version is { } version)
            {
                writer.WriteString("version", version);
                writer.WriteBoolean("atLeast", entry.AtLeast);
            }

            writer.WriteStartArray("words");
            foreach (MayUseWord word in entry.Words)
            {
                writer.WriteStartObject();
                writer.WriteString("word", word.Word);
                writer.WriteStartArray("parts");
                foreach (string part in word.Parts.Take(WrittenParts))
                {
                    writer.WriteStringValue(part);
                }

                writer.WriteEndArray();
                if (word.Parts.Count > WrittenParts)
                {
                    writer.WriteNumber("moreParts", word.Parts.Count - WrittenParts);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
