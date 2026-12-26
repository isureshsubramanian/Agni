using System.Text;
using System.Text.Json.Nodes;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;

namespace Agni.Cli;

internal sealed class EdgeCall
{
    public const string Json = "application/json";

    public const string Form = "application/x-www-form-urlencoded";

    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);

    private readonly RouteFacts _route;

    public EdgeCall(RouteFacts route, EdgeValues values)
    {
        _route = route;
        foreach (RouteInputFacts input in route.Inputs.Where(IsGiven))
        {
            _values[input.Name] = values.Valid(input.Type, IsWords(input));
        }
    }

    private EdgeCall(EdgeCall other)
    {
        _route = other._route;
        _values = new Dictionary<string, JsonNode?>(other._values, StringComparer.Ordinal);
        LeftOut.UnionWith(other.LeftOut);
    }

    public HashSet<string> LeftOut { get; } = new(StringComparer.Ordinal);

    public string? RawBody { get; set; }

    public string? ContentType { get; set; }

    public string ExtraQuery { get; set; } = string.Empty;

    public IReadOnlyDictionary<string, JsonNode?> Values => _values;

    public static bool IsGiven(RouteInputFacts input) =>
        input.Source is WebInputSource.Path or WebInputSource.Query or WebInputSource.Header or WebInputSource.Json or WebInputSource.Form;

    public static bool IsBody(RouteInputFacts input) => input.Source is WebInputSource.Json or WebInputSource.Form;

    public static bool IsWords(RouteInputFacts input) => input.Source != WebInputSource.Json;

    public EdgeCall With(string input, JsonNode? value)
    {
        var changed = new EdgeCall(this);
        changed._values[input] = value;
        return changed;
    }

    public EdgeCall Without(string input)
    {
        var changed = new EdgeCall(this);
        changed.LeftOut.Add(input);
        return changed;
    }

    public EdgeCall With(string? rawBody, string? contentType, string extraQuery = "") =>
        new(this) { RawBody = rawBody, ContentType = contentType, ExtraQuery = extraQuery };

    public string BodyText()
    {
        if (RawBody is not null)
        {
            return RawBody;
        }

        if (_route.Body is not { } input)
        {
            return string.Empty;
        }

        JsonNode? body = _values[input.Name];
        return input.Source == WebInputSource.Json ? body?.ToJsonString() ?? "null"
            : body is JsonObject fields ? string.Join('&', fields.Where(static pair => pair.Value is not null).Select(static pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(EdgeSource.Word(pair.Value))))
            : EdgeSource.Word(body);
    }

    public EdgeRequest Request()
    {
        var address = new StringBuilder();
        foreach (WebPiece piece in _route.Route.Pieces)
        {
            address.Append('/').Append(piece.IsValue ? Uri.EscapeDataString(EdgeSource.Word(Of(WebInputSource.Path, piece.Text))) : piece.Text);
        }

        if (address.Length == 0)
        {
            address.Append('/');
        }

        string[] query = [.. _route.Inputs.Where(input => input.Source == WebInputSource.Query && !LeftOut.Contains(input.Name) && _values[input.Name] is not null)
            .Select(input => Uri.EscapeDataString(input.Key) + "=" + Uri.EscapeDataString(EdgeSource.Word(_values[input.Name]))), .. ExtraQuery.Length == 0 ? Array.Empty<string>() : [ExtraQuery]];
        if (query.Length > 0)
        {
            address.Append('?').AppendJoin('&', query);
        }

        var headers = _route.Inputs.Where(input => input.Source == WebInputSource.Header && !LeftOut.Contains(input.Name) && _values[input.Name] is not null)
            .DistinctBy(static input => input.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static input => input.Key, input => EdgeSource.Word(_values[input.Name]), StringComparer.OrdinalIgnoreCase);
        string? type = ContentType ?? _route.Body?.Source switch
        {
            WebInputSource.Json => Json,
            WebInputSource.Form => Form,
            _ => null,
        };
        return new EdgeRequest(_route.Method, address.ToString(), headers, type, BodyText());
    }

    private JsonNode? Of(WebInputSource source, string key) =>
        _route.Inputs.FirstOrDefault(input => input.Source == source && input.Key == key) is { } found ? _values[found.Name] : EdgeValues.PlainText;
}
