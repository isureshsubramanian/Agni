using Agni.CheckedText;

namespace Agni.Drafts.Checks;

public sealed class DraftHandle : IHandleLibrary
{
    public string ModuleName => "drafts";

    public string HandleName => "Draft";

    public string ErrorName => "DraftError";

    public string OpenName => "open";

    public string BlockName => "together";

    public string Subject => "draft";

    public string ExampleName => "d";

    public IReadOnlyList<HandleFunction> Functions { get; } =
    [
        new("add", HandleAnswer.Number) { Changes = true, Values = [new("line", "Text")] },
        new("add_many", HandleAnswer.Count) { Changes = true, Many = true },
        new("count", HandleAnswer.Number),
        new("last", HandleAnswer.Text),
        new("lines", HandleAnswer.Rows) { HasMost = true },
        new("line_at", HandleAnswer.Row) { Values = [new("number", "Int")] },
        new("find", HandleAnswer.Rows) { TakesText = true, HasMost = true, Example = "find(draft\"starts with $1\", \"a\", most: 10)" },
        new("with_room", HandleAnswer.Handle)
        {
            Values = [new("lines", "Int") { Range = new(1, 100, "A draft has room for at least 1 line.", "A draft has room for at most 100 lines.") }],
            Example = "with_room(10)",
        },
    ];
}
