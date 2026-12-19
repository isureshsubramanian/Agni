namespace Agni.Core;

public enum CoreTypeKind
{
    Nothing,

    IntType,

    FloatType,

    Bool,

    Text,

    Byte,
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

    public string Name { get; }

    public override string ToString() => Name;
}
