using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Agni.Database;

internal sealed record SavedCommand(bool IsChange, string Sent, string[] Values, DatabaseColumn[] Columns)
{
    internal bool Matches(DatabaseShape shape) =>
        Values.SequenceEqual(shape.Values, StringComparer.Ordinal) && Columns.SequenceEqual(shape.Columns);
}

internal sealed record SavedDatabase(IReadOnlyList<SavedCommand> Commands)
{
    internal static bool TryRead(string text, string engine, [NotNullWhen(true)] out SavedDatabase? saved)
    {
        saved = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.GetProperty("kind").GetString() != engine)
            {
                return false;
            }

            _ = root.GetProperty("changeRecord").GetBoolean();
            List<SavedCommand> commands = [];
            foreach (JsonElement item in root.GetProperty("commands").EnumerateArray())
            {
                string? use = item.GetProperty("use").GetString();
                if (use is not ("change" or "read"))
                {
                    return false;
                }

                _ = RequiredText(item.GetProperty("command"));
                string sent = RequiredText(item.GetProperty("sent"));
                var values = item.GetProperty("values").EnumerateArray().Select(RequiredText).ToArray();
                var columns = item.GetProperty("columns").EnumerateArray().Select(static field => new DatabaseColumn(
                    RequiredText(field.GetProperty("name")), RequiredText(field.GetProperty("type")), field.GetProperty("mayBeEmpty").GetBoolean())).ToArray();
                commands.Add(new(use == "change", sent, values, columns));
            }

            saved = new(commands);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return false;
        }
    }

    private static string RequiredText(JsonElement element) => element.GetString() ?? throw new JsonException();
}
