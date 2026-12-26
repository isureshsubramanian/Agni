using Agni.Metadata.Foreign;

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

    List,

    Map,

    TypeParameter,

    Range,

    Set,

    Function,

    Seq,

    Interface,

    ForeignObject,

    Database,

    Secret,

    CheckedText,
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

    public static AgniType Database { get; } = new(TypeKind.Database, DatabaseTypes.DatabaseName);

    public DataTypeSymbol? Data { get; private set; }

    public InterfaceSymbol? Interface { get; private set; }

    public bool IsData => Kind is TypeKind.Record or TypeKind.Choice or TypeKind.Option or TypeKind.Result;

    public AgniType? Element { get; private set; }

    public AgniType? Base { get; private set; }

    public RangeTypeSymbol? Range { get; private set; }

    public AgniType? Failure { get; private set; }

    public AgniType? Key { get; private set; }

    public TypeParameterLimit? Limit { get; internal init; }

    public int Position { get; private set; }

    public bool IsCollection => Kind is TypeKind.List or TypeKind.Map;

    public bool IsSet => Kind == TypeKind.Set;

    public bool IsFunction => Kind == TypeKind.Function;

    public IReadOnlyList<AgniType> Parameters { get; private set; } = [];

    public bool IsBuiltInData => Kind is TypeKind.Option or TypeKind.Result || ReferenceEquals(this, BuiltInTypes.ForeignError) || ReferenceEquals(this, BuiltInTypes.DatabaseError) || BuiltInTypes.IsJson(this) || BuiltInTypes.IsSettingsError(this) || BuiltInTypes.IsCallError(this) || BuiltInTypes.IsFileRouteType(this) || BuiltInTypes.IsWebTestType(this);

    public static IReadOnlyList<AgniType> Named { get; } = [IntType, FloatType, Bool, Text, Byte, Nothing];

    public TypeKind Kind { get; }

    public string Name { get; }

    public bool IsError => Kind == TypeKind.Error;

    public bool IsNumber => Kind is TypeKind.IntType or TypeKind.FloatType;

    public bool CanBeInsertedInText => Kind is TypeKind.Set or TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text or TypeKind.Byte
        or TypeKind.Record or TypeKind.Choice or TypeKind.Option or TypeKind.Result or TypeKind.Range or TypeKind.List or TypeKind.Map or TypeKind.Interface or TypeKind.TypeParameter or TypeKind.CheckedText;

    public AgniType Plain => Base ?? this;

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

    internal ForeignObjectType? ForeignObject { get; private set; }

    public NamedType? ForeignClrValueType => ForeignObject?.ClrValueType;

    internal static AgniType ForForeignObject(ForeignObjectType definition, IReadOnlyList<AgniType> arguments) =>
        new(TypeKind.ForeignObject, arguments.Count == 0 ? definition.Name : definition.Name + "<" + string.Join(", ", arguments) + ">")
        {
            ForeignObject = definition,
            Parameters = arguments,
        };

    internal static AgniType ForInterface(string name) => new(TypeKind.Interface, name);

    internal void Attach(InterfaceSymbol symbol) => Interface ??= symbol;

    internal void Attach(DataTypeSymbol data) => Data ??= data;

    internal static AgniType ForBuiltIn(TypeKind kind, string name, AgniType? element, AgniType? failure) =>
        new(kind, name) { Element = element, Failure = failure };

    internal static AgniType ForFunction(string name, IReadOnlyList<AgniType> parameters, AgniType result) =>
        new(TypeKind.Function, name) { Parameters = [.. parameters], Element = result };

    internal static AgniType ForCollection(TypeKind kind, string name, AgniType? key, AgniType element) =>
        kind is TypeKind.List or TypeKind.Map or TypeKind.Set
            ? new AgniType(kind, name) { Key = key, Element = element }
            : throw new ArgumentOutOfRangeException(nameof(kind), "Only lists and maps are made this way.");

    internal static AgniType ForWebValue(TypeKind kind, string name) =>
        kind is TypeKind.Secret or TypeKind.CheckedText
            ? new AgniType(kind, name)
            : throw new ArgumentOutOfRangeException(nameof(kind), "Only checked values are made this way.");

    internal static AgniType ForRange(string name, AgniType baseType) => new(TypeKind.Range, name) { Base = baseType };

    internal void Attach(RangeTypeSymbol range) => Range ??= range;

    public static AgniType ForTypeParameter(string name, int position) => ForTypeParameter(name, position, null);

    internal static AgniType ForTypeParameter(string name, int position, TypeParameterLimit? limit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        return new AgniType(TypeKind.TypeParameter, name) { Position = position, Limit = limit };
    }

    public override string ToString() => Name;
}
