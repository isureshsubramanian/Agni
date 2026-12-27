namespace Agni.Runtime;

public sealed class LibraryCommand(string written, string sent, string verb, string? insertTable, string[] insertColumns, string[] columns)
{
    public string Written { get; } = written;

    public string Sent { get; } = sent;

    public string Verb { get; } = verb;

    public string? InsertTable { get; } = insertTable;

    public IReadOnlyList<string> InsertColumns { get; } = insertColumns;

    public IReadOnlyList<string> Columns { get; } = columns;
}
