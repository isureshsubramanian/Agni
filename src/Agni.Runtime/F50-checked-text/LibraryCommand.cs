namespace Agni.Runtime;

public sealed class LibraryCommand(string written, string sent, string verb, string? insertTable, string[] insertColumns, string[] columns)
{
    public LibraryCommand(string written, string sent, string[] notes, string[] columns)
        : this(written, sent, NotesNamed(notes, "verb").FirstOrDefault() ?? string.Empty, NotesNamed(notes, "table").FirstOrDefault(), NotesNamed(notes, "columns"), columns)
    {
    }

    public string Written { get; } = written;

    public string Sent { get; } = sent;

    public string Verb { get; } = verb;

    public string? InsertTable { get; } = insertTable;

    public IReadOnlyList<string> InsertColumns { get; } = insertColumns;

    public IReadOnlyList<string> Columns { get; } = columns;

    private static string[] NotesNamed(string[] notes, string name) =>
        [.. notes.Where(note => note.StartsWith(name + ":", StringComparison.Ordinal)).Select(note => note[(name.Length + 1)..])];
}
