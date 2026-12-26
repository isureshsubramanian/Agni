using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Access;

internal sealed class AccountBody
{
    private const string FormType = "application/x-www-form-urlencoded";

    private const int MostFields = 8;

    private readonly Dictionary<string, string> _fields;

    private AccountBody(Dictionary<string, string> fields) => _fields = fields;

    public static async Task<AccountBody> ReadAsync(WebRoute route, HttpContext context, IReadOnlyList<string> allowed, CancellationToken cancellationToken)
    {
        if (route.Method == "GET")
        {
            BodyReader.RefuseBody(context.Request);
            return new AccountBody(new Dictionary<string, string>(StringComparer.Ordinal));
        }

        if (allowed.Count == 0 && context.Request is { ContentLength: null or 0, ContentType: null or "", Headers.TransferEncoding.Count: 0 })
        {
            return new AccountBody(new Dictionary<string, string>(StringComparer.Ordinal));
        }

        string type = context.Request.ContentType ?? string.Empty;
        bool form = type.StartsWith(FormType, StringComparison.OrdinalIgnoreCase);
        RouteLimits limits = route.Limits ?? new RouteLimits();
        string text = await BodyReader.ReadTextAsync(route with { Body = form ? BodyKind.Form : BodyKind.Json }, context, limits, cancellationToken).ConfigureAwait(false)
            ?? string.Empty;
        Dictionary<string, string> fields = form ? Form(text) : Json(text);
        string[] unknown = [.. fields.Keys.Where(name => !allowed.Contains(name, StringComparer.Ordinal))];
        if (unknown.Length > 0)
        {
            throw Wrong(unknown[0], "is not a field of this address");
        }

        return new AccountBody(fields);
    }

    public string Text(string name) =>
        _fields.TryGetValue(name, out string? value) && value.Length > 0 ? value : throw Wrong(name, "is missing");

    public string? Maybe(string name) => _fields.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;

    public long Number(string name) =>
        long.TryParse(Text(name), NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0
            ? number
            : throw Wrong(name, "must be a whole number above 0");

    public static WebFailureException Wrong(string field, string message) =>
        new(400, "wrong-input", "The input is not right") { Problems = [new InputProblem(FieldName.Shown(field), message)] };

    private static Dictionary<string, string> Json(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Wrong("body", "must be a JSON object");
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                string value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString()!,
                    JsonValueKind.Number when property.Value.TryGetInt64(out long number) => number.ToString(CultureInfo.InvariantCulture),
                    _ => throw Wrong(property.Name, "must be a text or a whole number"),
                };
                if (fields.Count >= MostFields || !fields.TryAdd(property.Name, value))
                {
                    throw Wrong(property.Name, "is given twice or there are too many fields");
                }
            }
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            throw Wrong("body", "is not JSON");
        }

        return fields;
    }

    private static Dictionary<string, string> Form(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in text.Length == 0 ? [] : text.Split('&'))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (!PercentText.TryDecode(equals < 0 ? pair : pair[..equals], plusIsSpace: true, out string? name) ||
                !PercentText.TryDecode(equals < 0 ? string.Empty : pair[(equals + 1)..], plusIsSpace: true, out string? value))
            {
                throw new WebFailureException(400, "bad-text", "The form is not clear");
            }

            if (fields.Count >= MostFields || !fields.TryAdd(name, value))
            {
                throw Wrong(name, "is given twice or there are too many fields");
            }
        }

        return fields;
    }
}
