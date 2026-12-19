using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class MemberLookupTests
{
    [Test(Smoke = true)]
    private static async Task File_ReadAllText_has_two_described_overloads(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.IO.File", "ReadAllText", cancellationToken).ConfigureAwait(false);
        Check.SameItems(
            [
                "static System.String System.IO.File.ReadAllText(System.String path)",
                "static System.String System.IO.File.ReadAllText(System.String path, System.Text.Encoding encoding)",
            ],
            members.Select(static m => m.Describe()).Order(StringComparer.Ordinal),
            "ReadAllText overloads");
        Check.True(members.All(static m => m.IsStatic && m.Kind == ForeignMemberKind.Method && m.Obsolete is null && m.IsUsable), "plain static methods");
    }

    [Test]
    private static async Task Parameter_types_carry_the_library_that_defines_them(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.IO.File", "ReadAllText", cancellationToken).ConfigureAwait(false);
        ForeignMember withEncoding = members.Single(static m => m.Parameters.Length == 2);
        var encoding = (NamedType)withEncoding.Parameters[1].Type;
        Check.Equal("encoding", withEncoding.Parameters[1].Name);
        Check.Equal(references.FindType(new TypeKey("System.Text", "Encoding"))!.Library.Name, encoding.Assembly);
        Check.Equal(NamedTypeKind.Class, encoding.Kind);
        Check.Equal(new PrimitiveType(System.Reflection.Metadata.PrimitiveTypeCode.String) { Nullability = Nullability.NotNull }, withEncoding.ReturnType);
    }

    [Test(Smoke = true)]
    private static async Task Generic_method_Enumerable_First_names_its_type_parameter(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.Linq.Enumerable", "First", cancellationToken).ConfigureAwait(false);
        ForeignMember first = ReferencePack.Single(members, "static TSource System.Linq.Enumerable.First<TSource>(System.Collections.Generic.IEnumerable<TSource> source)");
        Check.SameItems(["TSource"], first.GenericParameters);
        var source = (GenericInstanceType)first.Parameters[0].Type;
        Check.Equal("System.Collections.Generic.IEnumerable`1", source.Definition.FullName);
        var argument = (GenericParameterType)source.Arguments[0];
        Check.True(argument.BelongsToMethod && argument.Index == 0, "the argument is the method's first type parameter");
        Check.Equal(Nullability.FollowsTypeArgument, first.ReturnType.Nullability);
    }

    [Test]
    private static async Task FirstOrDefault_may_return_nothing(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.Linq.Enumerable", "FirstOrDefault", cancellationToken).ConfigureAwait(false);
        ForeignMember member = ReferencePack.Single(members, "static TSource? System.Linq.Enumerable.FirstOrDefault<TSource>(System.Collections.Generic.IEnumerable<TSource> source)");
        Check.Equal(Nullability.MayBeNull, member.ReturnType.Nullability);
    }

    [Test]
    private static async Task Environment_NewLine_is_a_static_read_only_property(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.Environment", "NewLine", cancellationToken).ConfigureAwait(false);
        ForeignMember newLine = members.Single();
        Check.Equal(ForeignMemberKind.Property, newLine.Kind);
        Check.True(newLine.IsStatic && newLine.CanRead && !newLine.CanWrite, "static, get only");
        Check.Equal("static System.String System.Environment.NewLine { get; }", newLine.Describe());
        Check.Equal(Nullability.NotNull, newLine.ReturnType.Nullability);
    }

    [Test]
    private static async Task Instance_property_and_indexer_are_described(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> length = await ReferencePack.MembersAsync("System.String", "Length", cancellationToken).ConfigureAwait(false);
        Check.True(!length.Single().IsStatic, "String.Length belongs to each string");
        IReadOnlyList<ForeignMember> item = await ReferencePack.MembersAsync("System.Collections.Generic.List`1", "Item", cancellationToken).ConfigureAwait(false);
        ForeignMember indexer = item.Single();
        Check.Equal("T System.Collections.Generic.List.Item[System.Int32 index] { get; set; }", indexer.Describe());
        Check.True(indexer.ReturnType is GenericParameterType { BelongsToMethod: false, Name: "T" }, "the indexer returns the type's own T");
    }

    [Test]
    private static async Task Constructors_are_found_with_their_parameters(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        MemberLookupResult result = ForeignLookup.FindConstructors(references, "System.Text.StringBuilder");
        Check.True(result.Found, result.Problem ?? "not found");
        Check.True(result.Members.All(static m => m.Kind == ForeignMemberKind.Constructor && !m.IsStatic), "instance constructors only");
        ForeignMember withCapacity = ReferencePack.Single(result.Members, "new System.Text.StringBuilder(System.Int32 capacity)");
        Check.Equal(Nullability.NotApplicable, withCapacity.Parameters[0].Type.Nullability);
        ReferencePack.Single(result.Members, "new System.Text.StringBuilder(System.String? value)");
    }

    [Test(Smoke = true)]
    private static async Task Missing_type_and_missing_member_are_plain_words_problems(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        MemberLookupResult noType = ForeignLookup.FindMembers(references, "System.IO.Fiel", "ReadAllText");
        Check.True(!noType.Found && noType.Members.IsEmpty, "no type");
        Check.Contains("No public type named 'System.IO.Fiel' was found", noType.Problem!);

        MemberLookupResult noMember = ForeignLookup.FindMembers(references, "System.IO.File", "ReadAllTxt");
        Check.True(!noMember.Found && noMember.Members.IsEmpty, "no member");
        Check.Equal("The type 'System.IO.File' has no public method, property or constructor named 'ReadAllTxt'.", noMember.Problem);
    }

    [Test]
    private static async Task Type_in_the_wrong_namespace_suggests_the_right_one(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        TypeLookupResult result = ForeignLookup.FindType(references, "System.File");
        Check.Contains("Did you mean System.IO.File?", result.Problem!);
    }

    [Test]
    private static async Task Wrong_case_member_suggests_the_right_name(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        MemberLookupResult result = ForeignLookup.FindMembers(references, "System.IO.File", "readalltext");
        Check.Contains("Did you mean 'ReadAllText'? Names are case-sensitive.", result.Problem!);
    }

    [Test]
    private static async Task Empty_names_are_refused_in_plain_words(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal("No type name was given.", ForeignLookup.FindMembers(references, " ", "ReadAllText").Problem);
        Check.Equal("No member name was given.", ForeignLookup.FindMembers(references, "System.IO.File", string.Empty).Problem);
        Check.Contains("contains a space", ForeignLookup.FindMembers(references, "System.IO.File", "Read AllText").Problem!);
    }

    [Test]
    private static async Task Property_accessor_methods_are_not_listed_as_methods(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        MemberLookupResult result = ForeignLookup.FindMembers(references, "System.Environment", "get_NewLine");
        Check.True(!result.Found, "get_NewLine is the property NewLine, not a method of its own");
    }
}
