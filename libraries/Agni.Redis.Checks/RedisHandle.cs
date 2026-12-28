using Agni.CheckedText;

namespace Agni.Redis.Checks;

public sealed class RedisHandle : IHandleLibrary
{
    private static readonly HandleValue Seconds = new("seconds", "Int")
    {
        RequiresLabel = true,
        Range = new(
            1,
            31_536_000,
            "The lifetime is at least 1 second. Write 'seconds: 1' or more.",
            "The lifetime is at most 31,536,000 seconds. Write 'seconds: 31_536_000' or less."),
    };

    public string ModuleName => "redis";

    public string HandleName => "Redis";

    public string ErrorName => "RedisError";

    public string OpenName => "open";

    public string Subject => "Redis store";

    public string ExampleName => "store";

    public IReadOnlyList<HandleFunction> Functions { get; } =
    [
        new("get", HandleAnswer.OptionalText) { Values = [new("key", "Text")] },
        new("set", HandleAnswer.Empty) { Values = [new("key", "Text"), new("value", "Text"), Seconds] },
        new("add", HandleAnswer.Number) { Values = [new("key", "Text"), new("increment", "Int"), Seconds] },
        new("remove", HandleAnswer.Empty) { Values = [new("key", "Text")] },
    ];
}
