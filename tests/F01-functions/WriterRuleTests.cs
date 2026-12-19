using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class WriterRuleTests
{
    [Test]
    private static async Task Unknown_method_lookup_names_the_overloads_that_exist(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("lookup", cancellationToken).ConfigureAwait(false);
        Outcome<MethodTarget> missing = kit.Catalog.FindMethod(kit.Type("System.Math"), "Abs", [ClrType.AgniText]);
        Check.True(!missing.Succeeded, "Math.Abs(String) does not exist");
        Check.Contains("System.Math.Abs(System.String) was not found in System.Runtime", missing.Problems[0]);
        Check.Contains("(System.Int64)", missing.Problems[0]);

        Outcome<ClrType> unknown = kit.Catalog.FindType("System.NoSuchThing");
        Check.True(!unknown.Succeeded, "an unknown type is reported");
        Check.Contains("System.NoSuchThing", unknown.Problems[0]);
    }

    [Test]
    private static async Task Base_library_types_come_from_public_reference_libraries(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("catalog", cancellationToken).ConfigureAwait(false);
        Check.Equal("System.Console", kit.Type("System.Console").Library!.Name, "Console's library");
        Check.Equal("System.Runtime", kit.Catalog.LibraryDefining("System.Object")!.Name, "Object's library");
        Check.Equal("System.Runtime", kit.Type("System.Runtime.CompilerServices.AsyncHelpers").Library!.Name, "AsyncHelpers' library");
        Check.True(kit.Type("Agni.Runtime.SourceLocation").IsValueType, "SourceLocation is a value type");
        Check.True(kit.Catalog.FindLibrary("System.Private.CoreLib") is null, "the private base library is not in the catalog");
    }

    [Test]
    private static async Task Parameters_are_limited_to_agni_value_types(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("paramtypes", cancellationToken).ConfigureAwait(false);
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
    }

    [Test]
    private static async Task Unbalanced_stack_at_return_is_refused(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("stack", cancellationToken).ConfigureAwait(false);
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
    }

    [Test]
    private static async Task Unplaced_label_and_missing_return_are_refused_at_build(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("labels", cancellationToken).ConfigureAwait(false);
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
    }

    [Test]
    private static async Task Async_method_needs_a_task_return_type(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("asyncrules", cancellationToken).ConfigureAwait(false);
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
    }

    [Test]
    private static async Task Compiler_library_uses_no_reflection_emit(CancellationToken cancellationToken)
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
    }
}
