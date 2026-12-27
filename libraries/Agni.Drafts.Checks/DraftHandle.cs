using Agni.CheckedText;

namespace Agni.Drafts.Checks;

public sealed class DraftHandle : IHandleLibrary
{
    public string ModuleName => "drafts";

    public string HandleName => "Draft";

    public string ErrorName => "DraftError";

    public string OpenName => "open";

    public string BlockName => "together";

    public IReadOnlyList<HandleFunction> Functions { get; } =
    [
        new("add", HandleAnswer.Number) { Changes = true, Values = [new("line", "Text")] },
        new("count", HandleAnswer.Number),
        new("last", HandleAnswer.Text),
    ];
}
