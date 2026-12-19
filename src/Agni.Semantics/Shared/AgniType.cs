namespace Agni.Semantics;

public enum TypeKind
{
    Error,

    Nothing,

    IntType,

    FloatType,

    Bool,

    Text,

    Byte,
}

public sealed class AgniType
{
    private AgniType(TypeKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public static AgniType Error { get; } = new(TypeKind.Error, "(unknown)");

    public static AgniType Nothing { get; } = new(TypeKind.Nothing, "Nothing");

    public static AgniType IntType { get; } = new(TypeKind.IntType, "Int");

    public static AgniType FloatType { get; } = new(TypeKind.FloatType, "Float");

    public static AgniType Bool { get; } = new(TypeKind.Bool, "Bool");

    public static AgniType Text { get; } = new(TypeKind.Text, "Text");

    public static AgniType Byte { get; } = new(TypeKind.Byte, "Byte");

    public static IReadOnlyList<AgniType> Named { get; } = [IntType, FloatType, Bool, Text, Byte, Nothing];

    public TypeKind Kind { get; }

    public string Name { get; }

    public bool IsError => Kind == TypeKind.Error;

    public bool IsNumber => Kind is TypeKind.IntType or TypeKind.FloatType;

    public bool CanBeInsertedInText => Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text or TypeKind.Byte;

    public static AgniType? FromName(string name)
    {
        foreach (AgniType type in Named)
        {
            if (string.Equals(type.Name, name, StringComparison.Ordinal))
            {
                return type;
            }
        }

        return null;
    }

    public override string ToString() => Name;
}
