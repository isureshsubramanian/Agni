using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Foreign;

internal static class SignatureDetailTests
{
    internal static Task Metadata_describes_signature_nullability(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text and span returns", ReadAllText_never_returns_null_but_GetDirectoryName_may),
                ("nullable value type", Nullable_value_type_is_a_generic_instance_shown_with_a_question_mark),
                ("generic arguments", Nullability_inside_type_arguments_is_read),
            ],
            cancellationToken);

    private static async Task ReadAllText_never_returns_null_but_GetDirectoryName_may(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> readAllText = await ReferencePack.MembersAsync("System.IO.File", "ReadAllText", cancellationToken).ConfigureAwait(false);
        Check.True(readAllText.All(static m => m.ReturnType.Nullability == Nullability.NotNull), "ReadAllText returns text");
        IReadOnlyList<ForeignMember> directory = await ReferencePack.MembersAsync("System.IO.Path", "GetDirectoryName", cancellationToken).ConfigureAwait(false);
        ForeignMember onText = ReferencePack.Single(directory, "static System.String? System.IO.Path.GetDirectoryName(System.String? path)");
        Check.Equal(Nullability.MayBeNull, onText.ReturnType.Nullability);
        Check.Equal(Nullability.MayBeNull, onText.Parameters[0].Type.Nullability);
        ForeignMember onSpan = ReferencePack.Single(directory, "static System.ReadOnlySpan<System.Char> System.IO.Path.GetDirectoryName(System.ReadOnlySpan<System.Char> path)");
        Check.Equal(Nullability.NotApplicable, onSpan.ReturnType.Nullability);
    }

    [Test]
    private static Task Metadata_signature_and_parameter_details(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parameter passing", Nonstandard_parameter_passing_is_read_from_metadata),
                ("params arrays and spans", Params_arrays_and_params_spans_are_marked),
                ("pointers and function pointers", Pointers_and_function_pointers_are_marked_not_usable),
                ("missing dependency only affects the requested signature", async token =>
                {
                    using CodeGenKit kit = CodeGenKit.Open("missing-signature-reference");
                    string library = "System.Text.Json.dll";
                    byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(ReferencePack.Folder, library), token).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(Path.Combine(kit.Folder, library), bytes, token).ConfigureAwait(false);
                    using ReferenceSet references = await ReferenceSet.OpenAsync(kit.Folder, token).ConfigureAwait(false);
                    const string type = "System.Text.Json.JsonDocument";
                    MemberLookupResult result = ForeignLookup.FindMembers(references, type, "ParseAsync");
                    Check.True(result.Found && result.SignatureProblem is null, "a type of a missing library keeps its written name");
                    Check.True(result.Members.All(static m => m.Parameters[0].Type is NamedType { FullName: "System.IO.Stream" }), "the first parameter");
                    const string needs = "foreign \"System.Text.Json.JsonDocument\" {\n    fn ParseAsync(a: Text, b: Text, c: Text) -> Text\n}\n";
                    Diagnostic refused = Checker.Check(Parser.Parse(new SourceFile("needs.agni", needs)), references).AllDiagnostics.Single();
                    Check.Equal(DiagnosticCodes.ForeignNoMatchingOverload.Code, refused.Code, refused.Message);
                    const string source = "foreign \"System.Text.Json.JsonDocument\" {\n    type Doc\n}\n";
                    CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("unused.agni", source)), references);
                    Check.True(!file.AllDiagnostics.Any(), DiagnosticText.Format(file.AllDiagnostics));
                }),
                ("damaged metadata only affects the requested signature", async token =>
                {
                    using CodeGenKit kit = CodeGenKit.Open("damaged-signature");
                    string library = "System.Runtime.dll";
                    byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(ReferencePack.Folder, library), token).ConfigureAwait(false);
                    using (var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(bytes)))
                    {
                        MetadataReader reader = pe.GetMetadataReader();
                        TypeDefinition math = reader.TypeDefinitions.Select(reader.GetTypeDefinition)
                            .Single(t => reader.StringComparer.Equals(t.Namespace, "System") && reader.StringComparer.Equals(t.Name, "Math"));
                        BlobHandle signature = math.GetMethods().Select(reader.GetMethodDefinition)
                            .Single(m => reader.StringComparer.Equals(m.Name, "Acos")).Signature;
                        Check.True(reader.GetBlobReader(signature).Length < 128, "the blob length has a one-byte prefix");
                        int start = pe.PEHeaders.MetadataStartOffset + reader.GetHeapMetadataOffset(HeapIndex.Blob)
                            + MetadataTokens.GetHeapOffset(signature) + 1;
                        bytes[start] = 0xff;
                    }

                    await File.WriteAllBytesAsync(Path.Combine(kit.Folder, library), bytes, token).ConfigureAwait(false);
                    using ReferenceSet references = await ReferenceSet.OpenAsync(kit.Folder, token).ConfigureAwait(false);
                    const string good = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n";
                    CheckedFile accepted = Checker.Check(Parser.Parse(new SourceFile("good.agni", good)), references);
                    Check.True(!accepted.AllDiagnostics.Any(), DiagnosticText.Format(accepted.AllDiagnostics));
                    const string bad = "foreign \"System.Math\" {\n    fn Acos(x: Float) -> Float\n}\n";
                    Diagnostic refused = Checker.Check(Parser.Parse(new SourceFile("bad.agni", bad)), references).AllDiagnostics.Single();
                    Check.Equal(DiagnosticCodes.ForeignNoMatchingOverload.Code, refused.Code);
                    Check.Contains("System.Math.Acos", refused.Message);
                    Check.Contains("metadata", refused.Message);
                }),
                ("obsolete members carry their message", Obsolete_members_carry_their_message),
            ],
            cancellationToken);

    private static async Task Nonstandard_parameter_passing_is_read_from_metadata(CancellationToken cancellationToken)
    {
        (string Type, string Member, string Signature, int Index, ParameterPassing Passing)[] rows =
        [
            ("System.Int32", "TryParse", "static System.Boolean System.Int32.TryParse(System.String? s, out System.Int32 result)", 0, ParameterPassing.Value),
            ("System.Int32", "TryParse", "static System.Boolean System.Int32.TryParse(System.String? s, out System.Int32 result)", 1, ParameterPassing.Out),
            ("System.Threading.Interlocked", "Increment", "static System.Int32 System.Threading.Interlocked.Increment(ref System.Int32 location)", 0, ParameterPassing.Ref),
            ("System.Threading.Volatile", "Read", "static System.Int32 System.Threading.Volatile.Read(ref readonly System.Int32 location)", 0, ParameterPassing.RefReadOnly),
        ];
        foreach (var row in rows)
        {
            IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync(row.Type, row.Member, cancellationToken).ConfigureAwait(false);
            ForeignMember overload = ReferencePack.Single(members, row.Signature);
            string label = $"{row.Type}.{row.Member} parameter {row.Index + 1}";
            Check.Equal(row.Passing, overload.Parameters[row.Index].Passing, label);
            if (row.Passing == ParameterPassing.Out)
            {
                Check.Equal("System.Int32", overload.Parameters[row.Index].Type.Describe(), label + ": the value's type");
                Check.True(members.All(static m => m.Parameters[^1].Passing == ParameterPassing.Out), label + ": every overload ends with out result");
            }
        }

        IReadOnlyList<ForeignMember> concat = await ReferencePack.MembersAsync("Microsoft.Extensions.Primitives.StringValues", "Concat", cancellationToken).ConfigureAwait(false);
        Check.True(concat.Any(static m => m.Parameters.Any(static p => p.Passing == ParameterPassing.In)), "StringValues.Concat takes an in parameter");
    }

    private static async Task Params_arrays_and_params_spans_are_marked(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> members = await ReferencePack.MembersAsync("System.IO.Path", "Combine", cancellationToken).ConfigureAwait(false);
        ForeignMember onArray = ReferencePack.Single(members, "static System.String System.IO.Path.Combine(params System.String[] paths)");
        Check.True(onArray.Parameters[0].Type is ArrayType { IsSingleDimensionZeroBased: true }, "a one-dimension array");
        ReferencePack.Single(members, "static System.String System.IO.Path.Combine(params System.ReadOnlySpan<System.String> paths)");
        Check.Equal(2, members.Count(static m => m.Parameters.Any(static p => p.IsParams)), "params overloads");
    }

    private static async Task Pointers_and_function_pointers_are_marked_not_usable(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> copy = await ReferencePack.MembersAsync("System.Buffer", "MemoryCopy", cancellationToken).ConfigureAwait(false);
        Check.True(copy.All(static m => !m.IsUsable && m.Parameters[0].Type is PointerType), "MemoryCopy takes pointers");
        IReadOnlyList<ForeignMember> initialize = await ReferencePack.MembersAsync("System.Runtime.InteropServices.Java.JavaMarshal", "Initialize", cancellationToken).ConfigureAwait(false);
        Check.True(initialize.All(static m => !m.IsUsable && m.Parameters[0].Type is FunctionPointerType), "JavaMarshal.Initialize takes a function pointer");
        IReadOnlyList<ForeignMember> readAllText = await ReferencePack.MembersAsync("System.IO.File", "ReadAllText", cancellationToken).ConfigureAwait(false);
        Check.True(readAllText.All(static m => m.IsUsable), "ReadAllText is usable");
    }

    private static async Task Obsolete_members_carry_their_message(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> copy = await ReferencePack.MembersAsync("System.String", "Copy", cancellationToken).ConfigureAwait(false);
        ObsoleteInfo? obsolete = copy.Single().Obsolete;
        Check.True(obsolete is { IsError: false }, "String.Copy is obsolete as a warning");
        Check.Contains("mutable strings", obsolete!.Message!);
    }

    private static async Task Nullable_value_type_is_a_generic_instance_shown_with_a_question_mark(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> compare = await ReferencePack.MembersAsync("System.Nullable", "Compare", cancellationToken).ConfigureAwait(false);
        ForeignMember member = ReferencePack.Single(compare, "static System.Int32 System.Nullable.Compare<T>(T? n1, T? n2)");
        Check.True(member.Parameters[0].Type is GenericInstanceType { IsNullableValueType: true, IsValueType: true }, "T? of a value type is Nullable<T>");
    }

    private static async Task Nullability_inside_type_arguments_is_read(CancellationToken cancellationToken)
    {
        IReadOnlyList<ForeignMember> concat = await ReferencePack.MembersAsync("System.String", "Concat", cancellationToken).ConfigureAwait(false);
        ForeignMember member = ReferencePack.Single(concat, "static System.String System.String.Concat(System.Collections.Generic.IEnumerable<System.String?> values)");
        var values = (GenericInstanceType)member.Parameters[0].Type;
        Check.Equal(Nullability.NotNull, values.Nullability, "the sequence itself");
        Check.Equal(Nullability.MayBeNull, values.Arguments[0].Nullability, "each item");
    }
}
