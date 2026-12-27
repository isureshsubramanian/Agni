using System.Collections.Immutable;
using System.Reflection;

namespace Agni.Metadata.Foreign;

public sealed record ForeignTypeDefinition(
    NamedType Type,
    ImmutableArray<ForeignGenericParameter> GenericParameters,
    ImmutableArray<ForeignMember> Members,
    ImmutableArray<TypeKey> NestedTypes,
    bool IsDelegate,
    ForeignMember? DelegateInvoke)
{
    public string? Problem { get; init; }

    public ImmutableArray<string> MemberProblems { get; init; } = [];

    public bool IsBoxableStruct { get; init; }
}

public sealed record ForeignGenericParameter(
    string Name,
    int Index,
    GenericParameterAttributes Attributes,
    Nullability Nullability,
    ImmutableArray<ForeignType> Constraints);
