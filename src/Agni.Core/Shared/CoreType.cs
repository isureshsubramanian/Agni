namespace Agni.Core;

public enum CoreTypeKind
{
    Nothing,

    IntType,

    FloatType,

    Bool,

    Text,

    Byte,

    Record,

    Choice,
}

public sealed record CoreType
{
    private CoreType(CoreTypeKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public static CoreType Nothing { get; } = new(CoreTypeKind.Nothing, "Nothing");

    public static CoreType IntType { get; } = new(CoreTypeKind.IntType, "Int");

    public static CoreType FloatType { get; } = new(CoreTypeKind.FloatType, "Float");

    public static CoreType Bool { get; } = new(CoreTypeKind.Bool, "Bool");

    public static CoreType Text { get; } = new(CoreTypeKind.Text, "Text");

    public static CoreType Byte { get; } = new(CoreTypeKind.Byte, "Byte");

    public CoreTypeKind Kind { get; }

    public bool IsData => Kind is CoreTypeKind.Record or CoreTypeKind.Choice;

    public string Name { get; }

    public static CoreType Data(CoreTypeKind kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return kind is CoreTypeKind.Record or CoreTypeKind.Choice
            ? new CoreType(kind, name)
            : throw new ArgumentOutOfRangeException(nameof(kind), "Only records and choices are made by name.");
    }

    public override string ToString() => Name;
}
