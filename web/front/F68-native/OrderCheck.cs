using System.Text.Json;

namespace AgniWeb.Front;

internal static class OrderCheck
{
    public static (StartOrder? Order, string Wrong) Read(ReadOnlyMemory<byte> content)
    {
        try
        {
            string wanted = WantedVersion(content);
            if (!wanted.Equals(LibraryVersion.Text, StringComparison.Ordinal))
            {
                string shown = Version.TryParse(wanted, out _) ? wanted : "another version";
                return (null, $"agniweb-front has version {LibraryVersion.Text} and the program needs {shown}. Build the website again with agniweb build and copy all its files.");
            }

            StartOrder? order = JsonSerializer.Deserialize(content.Span, WireJson.Default.StartOrder);
            return (order, "The start order is empty.");
        }
        catch (JsonException)
        {
            return (null, "The start order is not clear. Build the website again with agniweb build and copy all its files.");
        }
    }

    private static string WantedVersion(ReadOnlyMemory<byte> content)
    {
        using JsonDocument order = JsonDocument.Parse(content);
        return order.RootElement.ValueKind == JsonValueKind.Object
            && order.RootElement.TryGetProperty("library", out JsonElement library)
            && library.ValueKind == JsonValueKind.String
            ? library.GetString() ?? ""
            : "";
    }
}
