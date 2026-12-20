using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class V02V03AsyncTests
{
    private const string Name = "waits";

    private const MethodImplAttributes RuntimeAsync = (MethodImplAttributes)0x2000;

    [Test]
    private static async Task V03_program_writer_marks_a_function_as_async(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("v03");
        try
        {
            await WriteWaitsAsync(folder, cancellationToken).ConfigureAwait(false);
            byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(folder, Name + ".dll"), cancellationToken).ConfigureAwait(false);
            using var program = new PEReader(new MemoryStream(bytes));
            MetadataReader reader = program.GetMetadataReader();
            MethodDefinition compute = reader.MethodDefinitions
                .Select(reader.GetMethodDefinition)
                .Single(m => reader.GetString(m.Name) == "Compute");
            Check.True((compute.ImplAttributes & RuntimeAsync) != 0, "the async mark was written into the program file");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task V02_runtime_async_works_with_no_switch(CancellationToken cancellationToken)
    {
        ProcessResult run = await RunWaitsAsync(environment: null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("42", run.Output.Trim(), "what the program printed");
    }

    private static async Task<ProcessResult> RunWaitsAsync(IReadOnlyDictionary<string, string?>? environment, CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("v02");
        try
        {
            await WriteWaitsAsync(folder, cancellationToken).ConfigureAwait(false);
            return await Emitted.RunAsync(folder, Name, environment, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task WriteWaitsAsync(string folder, CancellationToken cancellationToken)
    {
        Type helpers = typeof(object).Assembly.GetType("System.Runtime.CompilerServices.AsyncHelpers")
            ?? throw new CheckFailedException("This .NET has no System.Runtime.CompilerServices.AsyncHelpers type.");
        MethodInfo awaitTask = helpers.GetMethod("Await", [typeof(Task)])
            ?? throw new CheckFailedException("AsyncHelpers has no Await(Task) method.");

        var assembly = new PersistedAssemblyBuilder(new AssemblyName(Name), typeof(object).Assembly);
        ModuleBuilder module = assembly.DefineDynamicModule(Name);
        TypeBuilder type = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);

        MethodBuilder compute = type.DefineMethod("Compute", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(Task<long>), Type.EmptyTypes);
        compute.SetImplementationFlags(MethodImplAttributes.IL | RuntimeAsync);
        ILGenerator il = compute.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, 20);
        il.Emit(OpCodes.Call, typeof(Task).GetMethod(nameof(Task.Delay), [typeof(int)])!);
        il.Emit(OpCodes.Call, awaitTask);
        il.Emit(OpCodes.Ldc_I8, 42L);
        il.Emit(OpCodes.Ret);

        MethodBuilder main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
        il = main.GetILGenerator();
        il.Emit(OpCodes.Call, compute);
        il.Emit(OpCodes.Callvirt, typeof(Task<long>).GetProperty(nameof(Task<long>.Result))!.GetMethod!);
        il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(long)])!);
        il.Emit(OpCodes.Ret);

        type.CreateType();
        await Emitted.SaveAsync(assembly, main, folder, Name, cancellationToken).ConfigureAwait(false);
    }
}
