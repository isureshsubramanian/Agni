using Agni.CheckedText;

namespace Agni.Database.Checks;

public sealed class DatabaseHandle : IHandleLibrary
{
    public string ModuleName => "database";

    public string HandleName => "Database";

    public string ErrorName => "DbError";

    public string OpenName => "open";

    public string BlockName => "transaction";

    public IReadOnlyList<HandleFunction> Functions { get; } =
    [
        new("read", HandleAnswer.Rows),
        new("read_one", HandleAnswer.Row),
        new("change", HandleAnswer.Count) { Changes = true },
        new("change_read", HandleAnswer.Rows) { Changes = true },
        new("change_many", HandleAnswer.Count) { Changes = true, Many = true },
        new("for_user", HandleAnswer.Handle) { Waits = false, Values = [new("name", "Text")] },
        new("with_limit", HandleAnswer.Handle) { Waits = false, Values = [new("seconds", "Int")] },
    ];
}
