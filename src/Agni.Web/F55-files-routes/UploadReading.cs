using System.Text;
using System.Text.Json;
using Agni.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Agni.Web;

internal static class UploadReading
{
    public const int LongestShownName = 255;

    public const string Unnamed = "upload";

    public const string FilesText = "{}";

    public static string ShownName(HttpRequest request)
    {
        string header = request.Headers.ContentDisposition.ToString();
        if (header.Length == 0 || !ContentDispositionHeaderValue.TryParse(header, out ContentDispositionHeaderValue? parsed))
        {
            return Unnamed;
        }

        string given = (parsed.FileNameStar.HasValue ? parsed.FileNameStar.Value : parsed.FileName.Value) ?? string.Empty;
        return ShownName(HeaderUtilities.RemoveQuotes(given).ToString());
    }

    public static string ShownName(string given)
    {
        ArgumentNullException.ThrowIfNull(given);
        int cut = given.LastIndexOfAny(['/', '\\']);
        string last = cut < 0 ? given : given[(cut + 1)..];
        var shown = new StringBuilder();
        foreach (Rune letter in last.EnumerateRunes())
        {
            if (Rune.IsControl(letter) || letter.Value is ':' or '"' or '<' or '>' or '|' or '*' or '?' || shown.Length + letter.Utf16SequenceLength > LongestShownName)
            {
                continue;
            }

            shown.Append(letter);
        }

        string text = shown.ToString().Trim().Trim('.');
        return text.Length == 0 ? Unnamed : text;
    }

    public static string Text(string shownName, long number)
    {
        using var memory = new MemoryStream();
        using (var json = new Utf8JsonWriter(memory))
        {
            json.WriteStartObject();
            json.WriteString(FileAccessChecks.ShownNameField, shownName);
            json.WriteNumber(FileAccessChecks.UploadNumberField, number);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }
}
