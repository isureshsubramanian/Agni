using System.Collections.Immutable;

namespace Agni.Metadata.Foreign;

public enum ForeignMemberKind
{
    Method,
    Property,
    Constructor,
    Field,
    Event,
}

public enum ParameterPassing
{
    Value,
    Ref,
    Out,
    In,
    RefReadOnly,
}

public sealed record ForeignParameter(
    string Name,
    ForeignType Type,
    ParameterPassing Passing,
    bool IsParams,
    bool IsOptional)
{
    public string Describe()
    {
        string passing = Passing switch
        {
            ParameterPassing.Ref => "ref ",
            ParameterPassing.Out => "out ",
            ParameterPassing.In => "in ",
            ParameterPassing.RefReadOnly => "ref readonly ",
            _ => string.Empty,
        };
        return (IsParams ? "params " : string.Empty) + passing + Type.Describe() + " " + Name + (IsOptional ? " = ..." : string.Empty);
    }

    public override string ToString() => Describe();
}

public sealed record ForeignMember(
    ForeignMemberKind Kind,
    NamedType DeclaringType,
    string Name,
    bool IsStatic,
    ImmutableArray<string> GenericParameters,
    ImmutableArray<ForeignParameter> Parameters,
    ForeignType ReturnType,
    ObsoleteInfo? Obsolete,
    bool CanRead,
    bool CanWrite)
{
    public ImmutableArray<ForeignGenericParameter> TypeParameters { get; init; } = [];

    public ForeignMember? Getter { get; init; }

    public ForeignMember? Setter { get; init; }

    public ForeignMember? Adder { get; init; }

    public ForeignMember? Remover { get; init; }

    public ForeignMember? Raiser { get; init; }

    public bool IsUsable => ReturnType.IsUsable && Parameters.All(static parameter => parameter.Type.IsUsable);

    public string Describe()
    {
        string owner = DeclaringType.FullNameWithoutArity;
        string generics = GenericParameters.IsEmpty ? string.Empty : "<" + string.Join(", ", GenericParameters) + ">";
        string parameters = string.Join(", ", Parameters.Select(static p => p.Describe()));
        string staticWord = IsStatic ? "static " : string.Empty;
        return Kind switch
        {
            ForeignMemberKind.Constructor => $"new {owner}({parameters})",
            ForeignMemberKind.Property => Parameters.IsEmpty
                ? $"{staticWord}{ReturnType.Describe()} {owner}.{Name} {{{Accessors()}}}"
                : $"{staticWord}{ReturnType.Describe()} {owner}.{Name}[{parameters}] {{{Accessors()}}}",
            ForeignMemberKind.Field => $"{staticWord}{ReturnType.Describe()} {owner}.{Name}",
            ForeignMemberKind.Event => $"{staticWord}event {ReturnType.Describe()} {owner}.{Name}",
            _ => $"{staticWord}{ReturnType.Describe()} {owner}.{Name}{generics}({parameters})",
        };
    }

    public bool Equals(ForeignMember? other) =>
        other is not null && string.Equals(Describe(), other.Describe(), StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Describe());

    public override string ToString() => Describe();

    private string Accessors() => (CanRead ? " get;" : string.Empty) + (CanWrite ? " set;" : string.Empty) + " ";
}
