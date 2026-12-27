using Agni.Diagnostics;


namespace Agni.Semantics;

public sealed record LibrarySettings(string Package, IReadOnlyDictionary<string, string> Values, string? Saved)
{
    public bool IsDescribing { get; init; }
}

public sealed record HandleField(string Name, string Type);

public sealed record CheckedCommand(string Written, string Sent, int Values, IReadOnlyDictionary<string, IReadOnlyList<string>> Notes)
{
    public IReadOnlyList<string> NoteList =>
        [.. Notes.OrderBy(static note => note.Key, StringComparer.Ordinal).SelectMany(static note => note.Value.Select(value => note.Key + ":" + value))];
}

public sealed record CheckedTextUse(string Written, bool Changes, TextSpan Span, IReadOnlyList<string> Values, IReadOnlyList<HandleField>? Fields)
{
    public string Package { get; init; } = HandleLibrary.DatabasePackage;

    public string Function { get; init; } = string.Empty;
}
