using System.Text.Json.Nodes;

namespace Agni.Extension.Tests;

internal static class Edits
{
    public static string Apply(string text, JsonNode edits)
    {
        foreach ((int start, int end, string replacement) in edits.AsArray()
            .Select(edit => (Offset(text, edit!["range"]!["start"]!), Offset(text, edit["range"]!["end"]!), (string)edit["newText"]!))
            .OrderByDescending(static edit => edit.Item1).ToArray())
        {
            text = string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
        }

        return text;
    }

    private static int Offset(string text, JsonNode position)
    {
        int start = 0;
        for (int line = 0; line < (int)position["line"]!; line++)
        {
            start = text.IndexOf('\n', start) + 1;
        }

        return start + (int)position["character"]!;
    }
}
