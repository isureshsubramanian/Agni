using System.Text.Json;

namespace Agni.Runtime;

public sealed class RouteCommandSet
{
    private RouteCommandSet(SourceLocation place, bool plain, IReadOnlyDictionary<string, RouteCommandText> routes)
    {
        Place = place;
        Plain = plain;
        Routes = routes;
    }

    internal SourceLocation Place { get; }

    internal bool Plain { get; }

    internal IReadOnlyDictionary<string, RouteCommandText> Routes { get; }

    internal static RouteCommandSet Read(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement;
        JsonElement place = root.GetProperty("place");
        var routes = new Dictionary<string, RouteCommandText>(StringComparer.Ordinal);
        foreach (JsonElement same in root.GetProperty("routes").EnumerateArray())
        {
            int[] values = [.. same.GetProperty("values").EnumerateArray().Select(static value => value.GetInt32())];
            var command = new RouteCommandText(same.GetProperty("sql").GetString()!, values);
            foreach (JsonElement route in same.GetProperty("routes").EnumerateArray())
            {
                routes.Add(route.GetString()!, command);
            }
        }

        return new RouteCommandSet(
            new SourceLocation(place.GetProperty("file").GetString()!, place.GetProperty("line").GetInt32(), place.GetProperty("column").GetInt32()),
            root.GetProperty("plain").GetBoolean(),
            routes);
    }
}
