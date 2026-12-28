namespace Agni.CheckedText;

public interface IHandleLibrary
{
    string ModuleName { get; }

    string HandleName { get; }

    string ErrorName { get; }

    string OpenName { get; }

    string? BlockName => null;

    string Subject { get; }

    string ExampleName { get; }

    HandleSection? Section => null;

    HandleAdvice Advice => HandleAdvice.None;

    IReadOnlyList<HandleFunction> Functions { get; }
}

public enum HandleAnswer
{
    Rows,

    Row,

    Count,

    Number,

    Text,

    Handle,

    Empty,

    OptionalText,
}

public sealed record HandleFunction(string Name, HandleAnswer Answer)
{
    public bool Waits => Answer != HandleAnswer.Handle;

    public bool GivesRows => Answer is HandleAnswer.Rows or HandleAnswer.Row;

    public bool Changes { get; init; }

    public bool Many { get; init; }

    public bool TakesText { get; init; }

    public bool HasMost { get; init; }

    public string? Example { get; init; }

    public IReadOnlyList<HandleValue> Values { get; init; } = [];
}

public sealed record HandleValue(string Name, string Type)
{
    public bool RequiresLabel { get; init; }

    public HandleRange? Range { get; init; }
}

public sealed record HandleRange(long Least, long Most, string TooSmall, string TooLarge);

public sealed record HandleSection(string Name, string Missing)
{
    public string? AllowsChanges { get; init; }

    public string? CheckCommand { get; init; }

    public string? SavedAnswer { get; init; }
}

public sealed record HandleAdvice
{
    public static HandleAdvice None { get; } = new();

    public string? ReadInLoop { get; init; }

    public string? ListPlace { get; init; }
}
