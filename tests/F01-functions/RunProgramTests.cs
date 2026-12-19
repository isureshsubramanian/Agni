using System.Reflection.Metadata;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class RunProgramTests
{
    [Test(Smoke = true)]
    private static async Task Hello_world_runs(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("hello", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Hello(kit, "hello"), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("hello from Agni: 42", run.Output.Trim(), "what the program printed");
    }

    [Test]
    private static async Task Recursive_factorial_with_checked_multiply_runs(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("factorial", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Factorial(kit, "factorial", 20), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("2432902008176640000", run.Output.Trim(), "20 factorial");
    }

    [Test]
    private static async Task Loop_with_branches_adds_one_to_a_hundred(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("loop", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.SumLoop(kit, "sum", 100), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("5050", run.Output.Trim(), "sum of 1 to 100");
    }

    [Test]
    private static async Task If_else_with_bool_function_and_text_runs(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("ifelse", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("parity");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");

        MethodWriter isEven = type.DefineMethod("isEven", ClrType.AgniBool, [new NamedParameter("n", ClrType.AgniInt)]);
        isEven.LoadArgument(0);
        isEven.LoadInt(2);
        isEven.Emit(ILOpCode.Rem);
        isEven.LoadInt(0);
        isEven.Emit(ILOpCode.Ceq);
        isEven.Return();

        MethodWriter describe = type.DefineMethod("describe", ClrType.AgniText, [new NamedParameter("n", ClrType.AgniInt)]);
        CodeLabel odd = describe.DefineLabel();
        describe.LoadArgument(0);
        describe.Call(isEven);
        describe.Branch(ILOpCode.Brfalse, odd);
        describe.LoadText("even");
        describe.Return();
        describe.MarkLabel(odd);
        describe.LoadText("odd");
        describe.Return();

        MethodTarget concat = kit.Method("System.String", "Concat", ClrType.AgniText, ClrType.AgniText);
        MethodWriter main = WriterKit.DefineMain(type);
        main.LoadText("7 is ");
        main.LoadInt(7);
        main.Call(describe);
        main.Call(concat);
        main.Call(kit.WriteLine(ClrType.AgniText));
        main.LoadInt(10);
        main.Call(isEven);
        main.Call(kit.WriteLine(ClrType.AgniBool));
        main.Return();
        program.SetEntryPoint(main);

        ProcessResult run = await kit.SaveAndRunAsync(program, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("7 is odd\nTrue", run.Output.Trim().ReplaceLineEndings("\n"), "what the program printed");
    }

    [Test]
    private static async Task Float_arithmetic_runs(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("float", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("halves");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        MethodWriter half = type.DefineMethod("half", ClrType.AgniFloat, [new NamedParameter("x", ClrType.AgniFloat)]);
        half.LoadArgument(0);
        half.LoadFloat(2.0);
        half.Emit(ILOpCode.Div);
        half.Return();
        MethodWriter main = WriterKit.DefineMain(type);
        main.LoadFloat(5.0);
        main.Call(half);
        main.Call(kit.WriteLine(ClrType.AgniFloat));
        main.Return();
        program.SetEntryPoint(main);

        ProcessResult run = await kit.SaveAndRunAsync(program, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("2.5", run.Output.Trim(), "half of five");
    }

    [Test]
    private static async Task Main_returning_an_exit_code_sets_the_process_exit_code(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("exitcode", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("exits");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        MethodWriter main = type.DefineMethod("Main", ClrType.ExitCode, []);
        main.LoadInt32(3);
        main.Return();
        program.SetEntryPoint(main);

        ProcessResult run = await kit.SaveAndRunAsync(program, cancellationToken).ConfigureAwait(false);
        Check.Equal(3, run.ExitCode, "exit code. " + run.Error);
    }

    [Test]
    private static async Task Checked_add_overflow_stops_with_the_dotnet_overflow(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("addovf", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("overflow");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        MethodWriter main = WriterKit.DefineMain(type);
        main.LoadInt(long.MaxValue);
        main.LoadInt(1);
        main.Emit(ILOpCode.Add_ovf);
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);

        ProcessResult run = await kit.SaveAndRunAsync(program, cancellationToken).ConfigureAwait(false);
        Check.True(run.ExitCode != 0, "an overflow must stop the program");
        Check.Contains("System.OverflowException", run.Error);
        Check.Equal(string.Empty, run.Output.Trim(), "nothing printed");
    }

    [Test]
    private static async Task Checked_multiply_overflow_in_recursion_stops(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("mulovf", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Factorial(kit, "bigfactorial", 21), cancellationToken).ConfigureAwait(false);
        Check.True(run.ExitCode != 0, "21 factorial does not fit in Int");
        Check.Contains("System.OverflowException", run.Error);
    }

    [Test(Smoke = true)]
    private static async Task Agni_runtime_checked_add_stops_with_agni_message_and_exit_code_70(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("agniovf", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("pricing");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        ClrType location = kit.Type("Agni.Runtime.SourceLocation");
        Outcome<MethodTarget> locationConstructor = kit.Catalog.FindConstructor(location, [ClrType.AgniText, ClrType.ExitCode, ClrType.ExitCode]);
        Check.True(locationConstructor.Succeeded, string.Join(" ", locationConstructor.Problems));
        MethodTarget add = kit.Method("Agni.Runtime.CheckedInt", "Add", ClrType.AgniInt, ClrType.AgniInt, location);

        MethodWriter main = WriterKit.DefineMain(type);
        main.LoadInt(long.MaxValue);
        main.LoadInt(1);
        main.LoadText("pricing.agni");
        main.LoadInt32(12);
        main.LoadInt32(9);
        main.NewObject(locationConstructor.Value);
        main.Call(add);
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);

        ProgramFiles files = await program.SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
        File.Copy(WriterKit.RuntimeLibraryPath, Path.Combine(kit.Folder, Path.GetFileName(WriterKit.RuntimeLibraryPath)));
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);

        Check.Equal(70, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at pricing.agni:12:9",
            run.Error.Trim(),
            "standard error");
        Check.Equal(string.Empty, run.Output, "nothing printed");
    }

    [Test]
    private static async Task Agni_runtime_checked_add_in_range_returns_the_sum(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("agniadd", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("adds");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        ClrType location = kit.Type("Agni.Runtime.SourceLocation");
        MethodTarget constructor = kit.Catalog.FindConstructor(location, [ClrType.AgniText, ClrType.ExitCode, ClrType.ExitCode]).Value;
        MethodWriter main = WriterKit.DefineMain(type);
        main.LoadInt(40);
        main.LoadInt(2);
        main.LoadText("adds.agni");
        main.LoadInt32(1);
        main.LoadInt32(1);
        main.NewObject(constructor);
        main.Call(kit.Method("Agni.Runtime.CheckedInt", "Add", ClrType.AgniInt, ClrType.AgniInt, location));
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);

        ProgramFiles files = await program.SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
        File.Copy(WriterKit.RuntimeLibraryPath, Path.Combine(kit.Folder, Path.GetFileName(WriterKit.RuntimeLibraryPath)));
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("42", run.Output.Trim(), "40 + 2");
    }

    [Test]
    private static async Task Async_method_returns_42_after_a_delay(CancellationToken cancellationToken)
    {
        using WriterKit kit = await WriterKit.OpenAsync("async", cancellationToken).ConfigureAwait(false);
        ProgramWriter program = kit.NewProgram("waits");
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
        ClrType task = kit.Type("System.Threading.Tasks.Task");
        Outcome<ClrType> taskOfInt = kit.Catalog.FindGenericType("System.Threading.Tasks.Task", [ClrType.AgniInt]);
        Check.True(taskOfInt.Succeeded, string.Join(" ", taskOfInt.Problems));

        MethodWriter compute = type.DefineAsyncMethod("compute", taskOfInt.Value, []);
        compute.LoadInt32(20);
        compute.Call(kit.Method(task, "Delay", ClrType.ExitCode));
        compute.Call(kit.Method("System.Runtime.CompilerServices.AsyncHelpers", "Await", task));
        compute.LoadInt(42);
        compute.Return();

        MethodWriter main = WriterKit.DefineMain(type);
        main.Call(compute);
        main.Call(kit.Method(taskOfInt.Value, "get_Result"));
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);

        ProgramFiles files = await program.SaveAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("42", run.Output.Trim(), "what the program printed");

        using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(files.ProgramPath));
        MetadataReader reader = pe.GetMetadataReader();
        MethodDefinition written = reader.MethodDefinitions.Select(reader.GetMethodDefinition).Single(m => reader.GetString(m.Name) == "compute");
        Check.True(((int)written.ImplAttributes & 0x2000) != 0, "the runtime-async mark is in the program file");
    }
}
