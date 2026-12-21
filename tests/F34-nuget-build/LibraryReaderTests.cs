using System.Runtime.Loader;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Functions;
using System.Globalization;
using System.Reflection;
using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;
using ReferencePack = Agni.Tests.Foreign.ReferencePack;
using Agni.Tests.Foundation;

namespace Agni.Tests.NugetBuild;

internal static class LibraryReaderTests
{
    private const string AssemblyName = "Agni.LibraryReaderFixture";
    private const string FixtureType = AssemblyName + ".ReaderFixture`1";

    [Test(Smoke = true)]
    private static async Task Library_reader_describes_public_members(CancellationToken cancellationToken)
    {
        string fixture = await BuildFixtureAsync(1, cancellationToken).ConfigureAwait(false);
        using ReferenceSet references = Open([fixture]);
        ForeignTypeDefinition type = Describe(references, FixtureType);

        (string Label, Action CheckRow)[] rows =
        [
            ("instance method", () =>
            {
                ForeignMember method = Member(type, "Transform");
                Check.True(method.Kind == ForeignMemberKind.Method && !method.IsStatic, "Transform is an instance method");
                Check.True(method.Parameters.Single().Type is GenericParameterType { Name: "T", BelongsToMethod: false, Index: 0 }, "Transform takes the declaring type parameter");
                Check.Equal(Nullability.MayBeNull, method.ReturnType.Nullability);
            }),
            ("properties and public accessors", () =>
            {
                ForeignMember text = Member(type, "Text");
                Check.True(text.Kind == ForeignMemberKind.Property && !text.IsStatic && text.CanRead && text.CanWrite, "Text exposes both public accessors");
                Check.Equal(Nullability.NotNull, text.Getter!.ReturnType.Nullability, "getter return");
                Check.Equal(Nullability.MayBeNull, text.Setter!.Parameters.Single().Type.Nullability, "setter value");
                Check.True(Member(type, "ReadOnly") is { CanRead: true, Setter: null, CanWrite: false }, "ReadOnly hides its setter");
                Check.True(Member(type, "WriteOnly") is { CanWrite: true, Getter: null, CanRead: false }, "WriteOnly hides its getter");
                ForeignMember indexer = Member(type, "Item");
                Check.Equal("index", indexer.Parameters.Single().Name);
                Check.Equal(Nullability.MayBeNull, indexer.Getter!.ReturnType.Nullability, "indexer return");
                Check.True(type.Members.All(static m => m.Name is not ("get_Text" or "set_Text")), "Accessors belong to their property descriptors");
            }),
            ("constructor", () =>
            {
                ForeignMember constructor = Member(type, ".ctor");
                Check.True(constructor.Kind == ForeignMemberKind.Constructor && !constructor.IsStatic, "Only the public instance constructor is described");
                Check.Equal(Nullability.MayBeNull, constructor.Parameters.Single().Type.Nullability);
            }),
            ("generic method", () =>
            {
                ForeignMember method = Member(type, "Convert");
                Check.True(!method.IsStatic && method.TypeParameters.Single() is { Name: "TResult", Index: 0, Nullability: Nullability.NotNull }, "Convert declares a non-null method type parameter");
                Check.True(method.ReturnType is GenericParameterType { BelongsToMethod: true, Index: 0, Name: "TResult" }, "The return refers to the method type parameter");
                Check.True(method.Parameters[1].Type is GenericInstanceType { Arguments: [GenericParameterType { BelongsToMethod: false }, PrimitiveType, GenericParameterType { BelongsToMethod: true }] }, "The function argument uses both generic scopes");
            }),
            ("generic type and nested type", () =>
            {
                Check.True(!type.IsDelegate && type.DelegateInvoke is null, "An ordinary class has no delegate signature");
                Check.True(type.GenericParameters.Single() is { Name: "T", Index: 0, Nullability: Nullability.MayBeNull }, "The declaring type parameter permits null");
                Check.Equal(FixtureType + "+Nested", type.NestedTypes.Single().FullName);
                Check.Equal("T", Describe(references, type.NestedTypes.Single().FullName).GenericParameters.Single().Name);
            }),
            ("generic delegate Invoke", () =>
            {
                ForeignTypeDefinition @delegate = Describe(references, AssemblyName + ".TextTransform`1");
                Check.True(@delegate.IsDelegate, "The delegate is identified from metadata");
                Check.Equal(GenericParameterAttributes.Contravariant, @delegate.GenericParameters.Single().Attributes & GenericParameterAttributes.VarianceMask);
                ForeignMember invoke = @delegate.DelegateInvoke!;
                Check.Equal("Invoke", invoke.Name);
                Check.True(!invoke.IsStatic && invoke.Parameters.Single().Type is GenericParameterType { Name: "T" }, "Invoke takes the delegate type parameter");
                Check.Equal(Nullability.MayBeNull, invoke.ReturnType.Nullability);
            }),
            ("nested nullability in a generic struct", () =>
                Check.True(Member(type, "Snapshot").ReturnType is ArrayType
                {
                    Nullability: Nullability.NotNull,
                    Element: GenericInstanceType
                    {
                        Nullability: Nullability.NotApplicable,
                        Arguments: [{ Nullability: Nullability.MayBeNull }, { Nullability: Nullability.NotNull }],
                    },
                }, "The tuple preserves each element annotation")),
            ("field and event", () =>
            {
                Check.True(Member(type, "Original") is { Kind: ForeignMemberKind.Field, CanWrite: false, ReturnType.Nullability: Nullability.MayBeNull }, "The readonly field is nullable");
                Check.True(Member(type, "Changed") is { Kind: ForeignMemberKind.Event, Adder: not null, Remover: not null, ReturnType.Nullability: Nullability.MayBeNull }, "The nullable event exposes add and remove");
            }),
        ];
        foreach ((string label, Action checkRow) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await TestRows.RunAsync(label, _ =>
            {
                checkRow();
                return Task.CompletedTask;
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Reference_sets_combine_library_paths(CancellationToken cancellationToken)
    {
        string first = await BuildFixtureAsync(1, cancellationToken).ConfigureAwait(false);
        string second = await BuildFixtureAsync(2, cancellationToken).ConfigureAwait(false);
        (string Label, string[] Extras, bool HasFixture, bool HasConflict)[] rows =
        [
            ("reference pack only", [], false, false),
            ("same extra library twice", [first, first], true, false),
            ("conflicting versions of the same library", [first, second], false, true),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReferenceSetBuildResult result = ReferenceSets.Build(new LibraryPaths(ReferencePack.Folder, row.Extras));
            using ReferenceSet? references = result.References;
            Check.Equal(!row.HasConflict, result.Succeeded, row.Label);
            if (row.HasConflict)
            {
                string problem = result.Problems.Single();
                Check.Contains(AssemblyName, problem);
                Check.Contains("1.0.0.0", problem);
                Check.Contains("2.0.0.0", problem);
                continue;
            }

            Check.True(ForeignLookup.FindType(references!, "System.String").Found, row.Label);
            Check.Equal(row.HasFixture, ForeignLookup.FindType(references!, FixtureType).Found, row.Label);
            Check.Equal(row.HasFixture ? 1 : 0, references!.Libraries.Count(library => library.Name == AssemblyName), row.Label);
        }
    }

    [Test]
    private static async Task Delegate_parameters_are_refused_in_one_point_zero(CancellationToken cancellationToken)
    {
        string fixture = await BuildFixtureAsync(1, cancellationToken).ConfigureAwait(false);
        using ReferenceSet references = Open([fixture]);
        (string Name, string Binding, string Functions, string Body)[] rows =
        [
            ("func-capture", "", "", ""),
            ("comparison", "Compare(callback: fn(Int, Int) -> Int) -> Int",
                "fn difference(a: Int, b: Int) -> Int { return a - b }\n",
                "    print(\"{Compare(difference)}\")"),
            ("custom-text", "Repair(callback: fn(Text) -> Text) -> Text",
                "fn keep(text: Text) -> Text { return text }\n",
                "    print(Repair(keep))"),
            ("absent-text", "GiveAbsent(callback: fn(Text) -> Text) -> Text",
                "fn ignore(text: Text) -> Text { return \"unused\" }\n",
                "    print(GiveAbsent(ignore))"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                string source = row.Name == "func-capture"
                    ? await File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F34-nuget-build", "Samples", "delegates.agni"), token).ConfigureAwait(false)
                    : "foreign \"Agni.LibraryReaderFixture.DelegateFixture\" {\n    fn " + row.Binding + "\n}\n"
                    + row.Functions + "fn main() {\n" + row.Body + "\n}\n";
                CheckedFile file = Checker.Check(Parser.Parse(new SourceFile(row.Name + ".agni", source)), references);
                Check.True(file.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.CrossingFunctionOrSequence.Code), DiagnosticText.Format(file.AllDiagnostics));
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static ForeignTypeDefinition Describe(ReferenceSet references, string typeName)
    {
        TypeLookupResult type = ForeignLookup.FindType(references, typeName);
        Check.True(type.Found, type.Problem ?? typeName);
        return ForeignLookup.DescribeType(references, type.Location!);
    }

    private static ForeignMember Member(ForeignTypeDefinition type, string name) =>
        type.Members.Single(member => member.Name == name);

    private static ReferenceSet Open(string[] extras)
    {
        ReferenceSetBuildResult result = ReferenceSets.Build(new LibraryPaths(ReferencePack.Folder, extras));
        return result.References ?? throw new CheckFailedException(string.Join(Environment.NewLine, result.Problems));
    }

    private static async Task<string> BuildFixtureAsync(int major, CancellationToken cancellationToken)
    {
        string version = major.ToString(CultureInfo.InvariantCulture) + ".0.0.0";
        string project = Path.Combine(Repo.Root, "tests", "_fixtures", "LibraryReader", "LibraryReader.csproj");
        string artifacts = Path.Combine(Repo.Root, "artifacts", "LibraryReaderFixture", version);
        string output = Path.Combine(artifacts, "output");
        ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(),
            ["build", project, "-nologo", "-v", "q", "-m:1", "-p:UseSharedCompilation=false", "-p:AssemblyVersion=" + version,
                "-p:ArtifactsPath=" + artifacts, "-o", output],
            Repo.Root, environment: null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        return Path.Combine(output, AssemblyName + ".dll");
    }
}
