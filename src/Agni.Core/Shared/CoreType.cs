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

    List,

    Map,

    TypeParameter,

    Set,

    Function,

    Captures,

    Seq,

    Interface,

    Started,

    ForeignObject,

    Database,

    DatabaseOpening,

    DatabaseAnswer,

    DatabaseValues,

    JsonInput,

    JsonOutput,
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

    public static CoreType Captures { get; } = new(CoreTypeKind.Captures, "$captures");

    public static CoreType Database { get; } = new(CoreTypeKind.Database, "Database");

    public static CoreType Handle(string name) => new(CoreTypeKind.Database, name);

    public static CoreType DatabaseOpening { get; } = new(CoreTypeKind.DatabaseOpening, "$database opening");

    public static CoreType DatabaseAnswer { get; } = new(CoreTypeKind.DatabaseAnswer, "$database answer");

    public static CoreType DatabaseValues { get; } = new(CoreTypeKind.DatabaseValues, "$database values");

    public static CoreType JsonInput { get; } = new(CoreTypeKind.JsonInput, "$json input");

    public static CoreType JsonOutput { get; } = new(CoreTypeKind.JsonOutput, "$json output");

    public CoreTypeKind Kind { get; }

    public IReadOnlyList<CoreType> Arguments { get; private init; } = [];

    public string? InterfaceLimit { get; init; }

    public int Position { get; private init; }

    public CoreType? LimitExample { get; private init; }

    public bool IsCollection => Kind is CoreTypeKind.List or CoreTypeKind.Map;

    public bool IsData => Kind is CoreTypeKind.Record or CoreTypeKind.Choice;

    public string Name { get; }

    public static CoreType Data(CoreTypeKind kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return kind is CoreTypeKind.Record or CoreTypeKind.Choice
            ? new CoreType(kind, name)
            : throw new ArgumentOutOfRangeException(nameof(kind), "Only records and choices are made by name.");
    }

    public static CoreType Data(CoreTypeKind kind, string name, IReadOnlyList<CoreType> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return Data(kind, name) with { Arguments = [.. arguments] };
    }

    public static CoreType ForeignObject(string name) => new(CoreTypeKind.ForeignObject, name);

    public static CoreType Interface(string name) => new(CoreTypeKind.Interface, name);

    public static CoreType ListOf(CoreType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CoreType(CoreTypeKind.List, "List<" + item.Name + ">") { Arguments = [item] };
    }

    public static CoreType SequenceOf(CoreType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CoreType(CoreTypeKind.Seq, "Seq<" + item.Name + ">") { Arguments = [item] };
    }

    public static CoreType MapOf(CoreType key, CoreType value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        return new CoreType(CoreTypeKind.Map, "Map<" + key.Name + ", " + value.Name + ">") { Arguments = [key, value] };
    }

    public static CoreType StartedOf(CoreType result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new CoreType(CoreTypeKind.Started, "Started<" + result.Name + ">") { Arguments = [result] };
    }

    public static CoreType SetOf(CoreType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CoreType(CoreTypeKind.Set, "Set<" + item.Name + ">") { Arguments = [item] };
    }

    public static CoreType FunctionOf(IReadOnlyList<CoreType> parameters, CoreType result)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(result);
        string name = "fn(" + string.Join(", ", parameters.Select(static p => p.Name)) + ")" + (result.Kind == CoreTypeKind.Nothing ? string.Empty : " -> " + result.Name);
        return new CoreType(CoreTypeKind.Function, name) { Arguments = [.. parameters, result] };
    }

    public bool IsComposite => Kind is CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set;

    public static CoreType Parameter(string name, int position, CoreType? limitExample = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        return new CoreType(CoreTypeKind.TypeParameter, name) { Position = position, LimitExample = limitExample };
    }

    public bool HoldsTypeParameter => Kind == CoreTypeKind.TypeParameter || Arguments.Any(static a => a.HoldsTypeParameter);

    public bool Equals(CoreType? other) =>
        other is not null && Kind == other.Kind && Position == other.Position && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Kind, Position, StringComparer.Ordinal.GetHashCode(Name));

    public override string ToString() => Name;
}
