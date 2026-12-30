using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal sealed record Declarations(Actor[] Actors, ActionRoute[] Routes, [property: JsonPropertyName("most_rows")] long MostRows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OperationPlan? Operations { get; init; }
}
internal sealed record Actor(string Name, long Number);
internal sealed record ActionRoute(SiteAddress Address, RowAction[] Actions);
internal sealed record RowAction(string Name, Resource Resource, [property: JsonPropertyName("require_all")] Condition[] RequireAll, Audience Allow, Effect Effect);
internal sealed record Resource(string Table, string Key, Ownership Ownership);
internal sealed record Relation(string Table, string Person, string Target);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OwnedBy), nameof(OwnedBy))]
[JsonDerivedType(typeof(Shared), nameof(Shared))]
internal abstract record Ownership;
internal sealed record OwnedBy(string Field) : Ownership;
internal sealed record Shared : Ownership;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(MemberOf), nameof(MemberOf))]
[JsonDerivedType(typeof(IsTrue), nameof(IsTrue))]
internal abstract record Condition(string Field);
internal sealed record MemberOf(string Field, Relation Via) : Condition(Field);
internal sealed record IsTrue(string Field) : Condition(Field);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Owner), nameof(Owner))]
[JsonDerivedType(typeof(Related), nameof(Related))]
[JsonDerivedType(typeof(Role), nameof(Role))]
internal abstract record Reason;
internal sealed record Owner : Reason;
internal sealed record Related(Relation Via) : Reason;
internal sealed record Role(string Name) : Reason;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(PublicAccess), nameof(PublicAccess))]
[JsonDerivedType(typeof(ProgramAccess), nameof(ProgramAccess))]
[JsonDerivedType(typeof(ProofForOne), nameof(ProofForOne))]
[JsonDerivedType(typeof(Identified), nameof(Identified))]
internal abstract record Audience;
internal sealed record PublicAccess : Audience;
internal sealed record ProgramAccess : Audience;
internal sealed record ProofForOne : Audience;
internal sealed record Identified([property: JsonPropertyName("any_of")] Reason[] AnyOf) : Audience;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ReadOne), nameof(ReadOne))]
[JsonDerivedType(typeof(ReadMany), nameof(ReadMany))]
[JsonDerivedType(typeof(CountRows), nameof(CountRows))]
[JsonDerivedType(typeof(Sum), nameof(Sum))]
[JsonDerivedType(typeof(Create), nameof(Create))]
[JsonDerivedType(typeof(ChangeOne), nameof(ChangeOne))]
[JsonDerivedType(typeof(RemoveOne), nameof(RemoveOne))]
internal abstract record Effect
{
    internal bool IsTotal => this is CountRows or Sum;
    internal bool IsRead => this is ReadOne or ReadMany || IsTotal;

    internal (Field? Key, Field[] Writes, Field[] Gives) Fields() => this switch
    {
        ReadOne one => (one.KeyFrom, [], one.Gives),
        ReadMany list => (null, [], list.Gives),
        CountRows count => (null, [], [count.Gives]),
        Sum sum => (null, [], [sum.Gives]),
        Create add => (null, add.Writes, add.Gives),
        ChangeOne change => (change.KeyFrom, change.Writes, change.Gives),
        RemoveOne remove => (remove.KeyFrom, [], []),
        _ => throw new InvalidOperationException(),
    };
}
internal sealed record ReadOne([property: JsonPropertyName("key_from")] Field KeyFrom, Field[] Gives) : Effect;
internal sealed record ReadMany(Field[] Gives, long Most) : Effect;
internal sealed record CountRows(Field Gives) : Effect;
internal sealed record Sum(Field Source, Field Gives) : Effect;
internal sealed record Create(Field[] Writes, Field[] Gives) : Effect;
internal sealed record ChangeOne([property: JsonPropertyName("key_from")] Field KeyFrom, Field[] Writes, Field[] Gives) : Effect;
internal sealed record RemoveOne([property: JsonPropertyName("key_from")] Field KeyFrom) : Effect;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(Declarations))]
[JsonSerializable(typeof(PermissionReview))]
[JsonSerializable(typeof(PermissionRules))]
[JsonSerializable(typeof(SiteAddress[]))]
internal sealed partial class DeclarationJson : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(PermissionReview))]
internal sealed partial class ReviewJson : JsonSerializerContext;
