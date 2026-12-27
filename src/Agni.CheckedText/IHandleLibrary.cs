namespace Agni.CheckedText;

public interface IHandleLibrary
{
    string ModuleName { get; }

    string HandleName { get; }

    string ErrorName { get; }

    string OpenName { get; }

    string BlockName { get; }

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
}

public sealed record HandleFunction(string Name, HandleAnswer Answer)
{
    public bool Waits { get; init; } = true;

    public bool Changes { get; init; }

    public bool Many { get; init; }

    public IReadOnlyList<HandleValue> Values { get; init; } = [];
}

public sealed record HandleValue(string Name, string Type);
