using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class WriterRuleTests
{
    [Test]
    private static Task Writer_rules_and_output_files(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Types and methods", Writer_rules_for_types_methods_and_validation),
                ("Metadata, debug files and configuration", WrittenFileTests.Written_assembly_metadata_debug_files_and_configuration),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Writer_rules_for_types_methods_and_validation(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Unknown method lookup names the overloads that exist",
                "lookup",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    Outcome<MethodTarget> missing = kit.Catalog.FindMethod(kit.Type("System.Math"), "Abs", [ClrType.AgniText]);
                    Check.True(!missing.Succeeded, "Math.Abs(String) does not exist");
                    Check.Contains("System.Math.Abs(System.String) was not found in System.Runtime", missing.Problems[0]);
                    Check.Contains("(System.Int64)", missing.Problems[0]);

                    Outcome<ClrType> unknown = kit.Catalog.FindType("System.NoSuchThing");
                    Check.True(!unknown.Succeeded, "an unknown type is reported");
                    Check.Contains("System.NoSuchThing", unknown.Problems[0]);
                }),
            (
                "Base library types come from public reference libraries",
                "catalog",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    Check.Equal("System.Console", kit.Type("System.Console").Library!.Name, "Console's library");
                    Check.Equal("System.Runtime", kit.Catalog.LibraryDefining("System.Object")!.Name, "Object's library");
                    Check.Equal("System.Runtime", kit.Type("System.Runtime.CompilerServices.AsyncHelpers").Library!.Name, "AsyncHelpers' library");
                    Check.True(kit.Type("Agni.Runtime.SourceLocation").IsValueType, "SourceLocation is a value type");
                    Check.True(kit.Catalog.FindLibrary("System.Private.CoreLib") is null, "the private base library is not in the catalog");
                }),
            (
                "Parameters are limited to agni value types",
                "paramtypes",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ClassWriter type = kit.NewProgram("rules").DefineStaticClass(string.Empty, "Program");
                    try
                    {
                        type.DefineMethod("f", ClrType.Void, [new NamedParameter("x", kit.Type("System.Console"))]);
                        Check.Fail("a Console parameter must be refused");
                    }
                    catch (ArgumentException refused)
                    {
                        Check.Contains("parameters may only be Int, Bool, Float, Text or Byte", refused.Message);
                    }
                }),
            (
                "Unbalanced stack at return is refused",
                "stack",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    MethodWriter main = WriterKit.DefineMain(kit.NewProgram("rules").DefineStaticClass(string.Empty, "Program"));
                    main.LoadInt(1);
                    try
                    {
                        main.Return();
                        Check.Fail("returning with a value left on the stack must be refused");
                    }
                    catch (InvalidOperationException refused)
                    {
                        Check.Contains("extra values left on the stack", refused.Message);
                    }
                }),
            (
                "Unplaced label and missing return are refused at build",
                "labels",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramWriter program = kit.NewProgram("rules");
                    MethodWriter main = WriterKit.DefineMain(program.DefineStaticClass(string.Empty, "Program"));
                    CodeLabel nowhere = main.DefineLabel();
                    main.Branch(ILOpCode.Br, nowhere);
                    try
                    {
                        program.Build();
                        Check.Fail("a jump to a label that is never placed must be refused");
                    }
                    catch (InvalidOperationException refused)
                    {
                        Check.Contains("never placed", refused.Message);
                    }

                    ProgramWriter second = kit.NewProgram("rules2");
                    MethodWriter open = WriterKit.DefineMain(second.DefineStaticClass(string.Empty, "Program"));
                    open.LoadInt(1);
                    open.Emit(ILOpCode.Pop);
                    try
                    {
                        second.Build();
                        Check.Fail("a method without a final return must be refused");
                    }
                    catch (InvalidOperationException refused)
                    {
                        Check.Contains("end it with a return", refused.Message);
                    }
                }),
            (
                "Async method needs a task return type",
                "asyncrules",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ClassWriter type = kit.NewProgram("rules").DefineStaticClass(string.Empty, "Program");
                    try
                    {
                        type.DefineAsyncMethod("f", ClrType.AgniInt, []);
                        Check.Fail("an async method returning Int must be refused");
                    }
                    catch (ArgumentException refused)
                    {
                        Check.Contains("Task or Task of Int", refused.Message);
                    }

                    MethodWriter plain = type.DefineAsyncMethod("g", kit.Type("System.Threading.Tasks.Task"), []);
                    plain.Return();
                    Check.True(plain.IsRuntimeAsync, "a Task method is accepted as async");
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Compiler library uses no reflection emit",
                static async cancellationToken =>
                {
                    string path = typeof(ProgramWriter).Assembly.Location;
                    byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                    using var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(bytes));
                    MetadataReader reader = pe.GetMetadataReader();
                    string[] emitTypes = [.. reader.TypeReferences
                        .Select(reader.GetTypeReference)
                        .Where(t => reader.GetString(t.Namespace) == "System.Reflection.Emit")
                        .Select(t => reader.GetString(t.Name))];
                    Check.SameItems([], emitTypes, "System.Reflection.Emit types used by Agni.Emit");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
