using System.Reflection.Metadata;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class RunProgramTests
{
    [Test]
    private static async Task Execution_of_programs_built_with_the_writer(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Recursive factorial with checked multiply runs",
                "factorial",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Factorial(kit, "factorial", 20), cancellationToken).ConfigureAwait(false);
                    Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
                    Check.Equal("2432902008176640000", run.Output.Trim(), "20 factorial");
                }),
            (
                "Loop with branches adds one to a hundred",
                "loop",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.SumLoop(kit, "sum", 100), cancellationToken).ConfigureAwait(false);
                    Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
                    Check.Equal("5050", run.Output.Trim(), "sum of 1 to 100");
                }),
            (
                "If else with bool function and text runs",
                "ifelse",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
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
                }),
            (
                "Float arithmetic runs",
                "float",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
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
                }),
            (
                "Main returning an exit code sets the process exit code",
                "exitcode",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramWriter program = kit.NewProgram("exits");
                    ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
                    MethodWriter main = type.DefineMethod("Main", ClrType.ExitCode, []);
                    main.LoadInt32(3);
                    main.Return();
                    program.SetEntryPoint(main);

                    ProcessResult run = await kit.SaveAndRunAsync(program, cancellationToken).ConfigureAwait(false);
                    Check.Equal(3, run.ExitCode, "exit code. " + run.Error);
                }),
            (
                "Checked add overflow stops with the dotnet overflow",
                "addovf",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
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
                }),
            (
                "Checked multiply overflow in recursion stops",
                "mulovf",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Factorial(kit, "bigfactorial", 21), cancellationToken).ConfigureAwait(false);
                    Check.True(run.ExitCode != 0, "21 factorial does not fit in Int");
                    Check.Contains("System.OverflowException", run.Error);
                }),
            (
                "Agni runtime checked add in range returns the sum",
                "agniadd",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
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
                }),
            (
                "Async method returns 42 after a delay",
                "async",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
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
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Hello world runs",
                "hello",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProcessResult run = await kit.SaveAndRunAsync(SamplePrograms.Hello(kit, "hello"), cancellationToken).ConfigureAwait(false);
                    Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
                    Check.Equal("hello from Agni: 42", run.Output.Trim(), "what the program printed");
                }),
            (
                "Agni runtime checked add stops with agni message and exit code 70",
                "agniovf",
                static async (input, cancellationToken) =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync(input, cancellationToken).ConfigureAwait(false);
                    ProgramWriter program = kit.NewProgram("pricing");
                    ClassWriter type = program.DefineStaticClass(string.Empty, "Program");
                    ClrType location = kit.Type("Agni.Runtime.SourceLocation");
                    Outcome<MethodTarget> locationConstructor = kit.Catalog.FindConstructor(location, [ClrType.AgniText, ClrType.ExitCode, ClrType.ExitCode]);
                    Check.True(locationConstructor.Succeeded, string.Join(" ", locationConstructor.Problems));
                    MethodTarget add = kit.Method("Agni.Runtime.CheckedInt", "Add", ClrType.AgniInt, ClrType.AgniInt, location);

                    MethodWriter main = WriterKit.DefineMain(type);
                    main.Call(kit.Method("Agni.Runtime.ProgramOutput", "UseUtf8"));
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
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }
}
