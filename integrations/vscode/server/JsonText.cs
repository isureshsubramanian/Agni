using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.LanguageServer;

internal static class JsonText
{
    private const string Replacement = "\\uFFFD";

    public static string? Of(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return JsonSerializer.Deserialize<string>(WithoutHalfPairs(value.GetRawText()));
        }
    }

    private static string WithoutHalfPairs(string raw)
    {
        var text = new StringBuilder(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            if (raw[i] != '\\')
            {
                text.Append(raw[i++]);
            }
            else if (CodeAt(raw, i) is not { } code)
            {
                text.Append(raw, i, 2);
                i += 2;
            }
            else if (char.IsHighSurrogate(code) && CodeAt(raw, i + 6) is { } next && char.IsLowSurrogate(next))
            {
                text.Append(raw, i, 12);
                i += 12;
            }
            else
            {
                text.Append(char.IsSurrogate(code) ? Replacement : raw.AsSpan(i, 6));
                i += 6;
            }
        }

        return text.ToString();
    }

    private static char? CodeAt(string raw, int index) =>
        index + 6 <= raw.Length && raw[index] == '\\' && raw[index + 1] == 'u'
        && ushort.TryParse(raw.AsSpan(index + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code) ? (char)code : null;
}
