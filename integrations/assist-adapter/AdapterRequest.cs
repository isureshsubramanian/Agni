using System.Text.Json;

namespace Agni.AssistAdapter;

internal sealed record AdapterRequest(string Purpose, IReadOnlyList<string> Texts, string ReplyShape)
{
    public static AdapterRequest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new AdapterException("the request on standard input is not valid JSON", AdapterException.BadRequest);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new AdapterException("the request is not one JSON object", AdapterException.BadRequest);
            }

            string purpose = ReadText(root, "purpose");
            string replyShape = ReadText(root, "replyShape");
            if (!root.TryGetProperty("texts", out JsonElement textsElement) || textsElement.ValueKind != JsonValueKind.Array)
            {
                throw new AdapterException("the request has no 'texts' array", AdapterException.BadRequest);
            }

            var texts = new List<string>();
            foreach (JsonElement item in textsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new AdapterException("every entry of 'texts' must be a string", AdapterException.BadRequest);
                }

                texts.Add(item.GetString() ?? string.Empty);
            }

            return new AdapterRequest(purpose, texts, replyShape);
        }
    }

    private static string ReadText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            throw new AdapterException($"the request has no '{name}' text", AdapterException.BadRequest);
        }

        string text = value.GetString() ?? string.Empty;
        if (text.Trim().Length == 0)
        {
            throw new AdapterException($"the request's '{name}' is empty", AdapterException.BadRequest);
        }

        return text.Trim();
    }
}
