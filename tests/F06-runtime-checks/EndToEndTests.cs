using System.Reflection;
using System.Reflection.Emit;
using Agni.Runtime;
using Agni.Tests.Foundation;
using Agni.Tests.Foundation.Probes;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class EndToEndTests
{
    private static readonly ConstructorInfo LocationConstructor =
        typeof(SourceLocation).GetConstructor([typeof(string), typeof(int), typeof(int)])!;

    [Test(Smoke = true)]
    private static Task Emitted_checks_stop_or_finish(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("emitted programs stop with the documented diagnostics", Emitted_programs_stop_with_the_documented_diagnostics),
                ("passing check lets the program finish normally", A_passing_check_lets_the_program_finish_normally),
            ],
            cancellationToken);

    private static async Task Emitted_programs_stop_with_the_documented_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Name, Action<ILGenerator> Emit, string Error, Action<ProcessResult>? CheckOutput)[] rows =
        [
            ("overflow", "e2e-overflow",
                static il =>
                {
                    il.Emit(OpCodes.Ldc_I8, long.MaxValue);
                    il.Emit(OpCodes.Ldc_I8, 1L);
                    EmitLocation(il, "pricing.agni", 12, 9);
                    il.Emit(OpCodes.Call, typeof(CheckedInt).GetMethod(nameof(CheckedInt.Add))!);
                    il.Emit(OpCodes.Pop);
                },
                "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at pricing.agni:12:9",
                static run => Check.Equal(string.Empty, run.Output, "nothing printed to standard output")),
            ("list index", "e2e-index",
                static il =>
                {
                    il.Emit(OpCodes.Ldc_I8, 10L);
                    il.Emit(OpCodes.Ldc_I4_3);
                    EmitLocation(il, "lists.agni", 4, 11);
                    il.Emit(OpCodes.Call, typeof(CheckedAccess).GetMethod(nameof(CheckedAccess.Index))!);
                    il.Emit(OpCodes.Pop);
                },
                "Agni stopped the program: list index out of range in a list of 3 items with index 10 at lists.agni:4:11", null),
            ("division by zero", "e2e-divzero",
                static il =>
                {
                    il.Emit(OpCodes.Ldc_I8, 10L);
                    il.Emit(OpCodes.Ldc_I8, 0L);
                    EmitLocation(il, "math.agni", 2, 5);
                    il.Emit(OpCodes.Call, typeof(CheckedInt).GetMethod(nameof(CheckedInt.Divide))!);
                    il.Emit(OpCodes.Pop);
                    il.Emit(OpCodes.Ldstr, "should not print");
                    il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
                },
                "Agni stopped the program: division by zero in 10 / 0 at math.agni:2:5",
                static run => Check.DoesNotContain("should not print", run.Output)),
            ("absent value", "e2e-absent",
                static il =>
                {
                    EmitLocation(il, "user.agni", 8, 3);
                    il.Emit(OpCodes.Call, typeof(CheckedAccess).GetMethod(nameof(CheckedAccess.FailAbsent))!);
                },
                "Agni stopped the program: unwrapped an absent value at user.agni:8:3", null),
        ];
        foreach (var row in rows)
        {
            try
            {
                ProcessResult run = await RunProgramAsync(row.Name, row.Emit, cancellationToken).ConfigureAwait(false);
                Check.Equal(70, run.ExitCode, "exit code");
                Check.Equal(row.Error, run.Error.Trim(), "standard error");
                row.CheckOutput?.Invoke(run);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    private static async Task A_passing_check_lets_the_program_finish_normally(CancellationToken cancellationToken)
    {
        ProcessResult run = await RunProgramAsync(
            "e2e-ok",
            static il =>
            {
                il.Emit(OpCodes.Ldc_I8, 40L);
                il.Emit(OpCodes.Ldc_I8, 2L);
                EmitLocation(il, "ok.agni", 1, 1);
                il.Emit(OpCodes.Call, typeof(CheckedInt).GetMethod(nameof(CheckedInt.Add))!);
                il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(long)])!);
            },
            cancellationToken).ConfigureAwait(false);

        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("42", run.Output.Trim(), "standard output");
        Check.Equal(string.Empty, run.Error, "standard error");
    }

    private static void EmitLocation(ILGenerator il, string file, int line, int column)
    {
        il.Emit(OpCodes.Ldstr, file);
        il.Emit(OpCodes.Ldc_I4, line);
        il.Emit(OpCodes.Ldc_I4, column);
        il.Emit(OpCodes.Newobj, LocationConstructor);
    }

    private static async Task<ProcessResult> RunProgramAsync(string name, Action<ILGenerator> body, CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder(name);
        try
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            ModuleBuilder module = assembly.DefineDynamicModule(name);
            TypeBuilder type = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            MethodBuilder main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
            ILGenerator il = main.GetILGenerator();
            il.Emit(OpCodes.Call, typeof(ProgramOutput).GetMethod(nameof(ProgramOutput.UseUtf8))!);
            body(il);
            il.Emit(OpCodes.Ret);
            type.CreateType();

            await Emitted.SaveAsync(assembly, main, folder, name, cancellationToken).ConfigureAwait(false);
            File.Copy(typeof(ProgramStop).Assembly.Location, Path.Combine(folder, "Agni.Runtime.dll"));
            return await Emitted.RunAsync(folder, name, environment: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
