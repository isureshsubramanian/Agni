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

    Record,

    Choice,

    Option,

    Result,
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

    public DataTypeSymbol? Data { get; private set; }

    public bool IsData => Kind is TypeKind.Record or TypeKind.Choice or TypeKind.Option or TypeKind.Result;

    public AgniType? Element { get; private set; }

    public AgniType? Failure { get; private set; }

    public bool IsBuiltInData => Kind is TypeKind.Option or TypeKind.Result || ReferenceEquals(this, BuiltInTypes.ForeignError);

    public static IReadOnlyList<AgniType> Named { get; } = [IntType, FloatType, Bool, Text, Byte, Nothing];

    public TypeKind Kind { get; }

    public string Name { get; }

    public bool IsError => Kind == TypeKind.Error;

    public bool IsNumber => Kind is TypeKind.IntType or TypeKind.FloatType;

    public bool CanBeInsertedInText => Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text or TypeKind.Byte
        or TypeKind.Record or TypeKind.Choice or TypeKind.Option or TypeKind.Result;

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

    internal static AgniType ForData(TypeKind kind, string name) =>
        kind is TypeKind.Record or TypeKind.Choice
            ? new AgniType(kind, name)
            : throw new ArgumentOutOfRangeException(nameof(kind), "Only records and choices are made this way.");

    internal void Attach(DataTypeSymbol data) => Data ??= data;

    internal static AgniType ForBuiltIn(TypeKind kind, string name, AgniType? element, AgniType? failure) =>
        new(kind, name) { Element = element, Failure = failure };

    public override string ToString() => Name;
}
