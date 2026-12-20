using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class MemberLookupTests
{
    [Test(Smoke = true)]
    private static Task Metadata_method_lookup_and_signature_nullability(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("method lookup reports overloads types and refused names", Method_lookup_reports_overloads_types_and_refused_names),
                ("metadata describes signature nullability", SignatureDetailTests.Metadata_describes_signature_nullability),
            ],
            cancellationToken);

    private static Task Method_lookup_reports_overloads_types_and_refused_names(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("ReadAllText overloads", File_ReadAllText_has_two_described_overloads),
                ("parameter type libraries", Parameter_types_carry_the_library_that_defines_them),
                ("generic method", Generic_method_Enumerable_First_names_its_type_parameter),
                ("nullable generic return", FirstOrDefault_may_return_nothing),
                ("member lookup diagnostics", Member_lookup_reports_why_names_are_refused),
                ("type namespace suggestion", Type_in_the_wrong_namespace_suggests_the_right_one),
            ],
            cancellationToken);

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

    private static async Task FirstOrDefault_may_return_nothing(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.Linq.Enumerable", "FirstOrDefault", cancellationToken).ConfigureAwait(false);
        ForeignMember member = ReferencePack.Single(members, "static TSource? System.Linq.Enumerable.FirstOrDefault<TSource>(System.Collections.Generic.IEnumerable<TSource> source)");
        Check.Equal(Nullability.MayBeNull, member.ReturnType.Nullability);
    }

    [Test]
    private static Task Public_properties_indexers_and_constructors_report_their_shapes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("static property", Environment_NewLine_is_a_static_read_only_property),
                ("instance property and indexer", Instance_property_and_indexer_are_described),
                ("constructors", Constructors_are_found_with_their_parameters),
            ],
            cancellationToken);

    private static async Task Environment_NewLine_is_a_static_read_only_property(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.Environment", "NewLine", cancellationToken).ConfigureAwait(false);
        ForeignMember newLine = members.Single();
        Check.Equal(ForeignMemberKind.Property, newLine.Kind);
        Check.True(newLine.IsStatic && newLine.CanRead && !newLine.CanWrite, "static, get only");
        Check.Equal("static System.String System.Environment.NewLine { get; }", newLine.Describe());
        Check.Equal(Nullability.NotNull, newLine.ReturnType.Nullability);
    }

    private static async Task Instance_property_and_indexer_are_described(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> length = await ReferencePack.MembersAsync("System.String", "Length", cancellationToken).ConfigureAwait(false);
        Check.True(!length.Single().IsStatic, "String.Length belongs to each string");
        IReadOnlyList<ForeignMember> item = await ReferencePack.MembersAsync("System.Collections.Generic.List`1", "Item", cancellationToken).ConfigureAwait(false);
        ForeignMember indexer = item.Single();
        Check.Equal("T System.Collections.Generic.List.Item[System.Int32 index] { get; set; }", indexer.Describe());
        Check.True(indexer.ReturnType is GenericParameterType { BelongsToMethod: false, Name: "T" }, "the indexer returns the type's own T");
    }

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

    private static async Task Member_lookup_reports_why_names_are_refused(CancellationToken cancellationToken)
    {
        (string Label, string Type, string Member, string? ExactProblem, string? ProblemPart, bool? EmptyMembers)[] rows =
        [
            ("missing type", "System.IO.Fiel", "ReadAllText", null, "No public type named 'System.IO.Fiel' was found", true),
            ("missing member", "System.IO.File", "ReadAllTxt", "The type 'System.IO.File' has no public method, property or constructor named 'ReadAllTxt'.", null, true),
            ("wrong case", "System.IO.File", "readalltext", null, "Did you mean 'ReadAllText'? Names are case-sensitive.", null),
            ("blank type", " ", "ReadAllText", "No type name was given.", null, null),
            ("empty member", "System.IO.File", string.Empty, "No member name was given.", null, null),
            ("space in member", "System.IO.File", "Read AllText", null, "contains a space", null),
            ("property accessor", "System.Environment", "get_NewLine", null, null, false),
        ];
        foreach (var row in rows)
        {
            ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
            MemberLookupResult result = ForeignLookup.FindMembers(references, row.Type, row.Member);
            if (row.EmptyMembers is bool emptyMembers)
            {
                Check.True(!result.Found && (!emptyMembers || result.Members.IsEmpty), row.Label);
            }

            if (row.ExactProblem is string exact)
            {
                Check.Equal(exact, result.Problem, row.Label);
            }

            if (row.ProblemPart is string part)
            {
                Check.True(result.Problem?.Contains(part, StringComparison.Ordinal) == true, $"{row.Label}: expected '{part}' in '{result.Problem}'");
            }
        }
    }

    private static async Task Type_in_the_wrong_namespace_suggests_the_right_one(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        TypeLookupResult result = ForeignLookup.FindType(references, "System.File");
        Check.Contains("Did you mean System.IO.File?", result.Problem!);
    }
}
