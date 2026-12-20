using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class V01ProgramWriterTests
{
    private const string Name = "hello";

    [Test(Smoke = true)]
    private static async Task V01_written_program_runs_and_carries_debug_information(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("v01");
        try
        {
            await WriteHelloAsync(folder, cancellationToken).ConfigureAwait(false);

            ProcessResult run = await Emitted.RunAsync(folder, Name, environment: null, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
            Check.Equal("hello from Agni phase 0: 42", run.Output.Trim(), "what the program printed");

            byte[] programBytes = await File.ReadAllBytesAsync(Path.Combine(folder, Name + ".dll"), cancellationToken).ConfigureAwait(false);
            using var program = new PEReader(new MemoryStream(programBytes));
            DebugDirectoryEntry codeView = program.ReadDebugDirectory().Single(static e => e.Type == DebugDirectoryEntryType.CodeView);
            Check.Equal(Name + ".pdb", program.ReadCodeViewDebugDirectoryData(codeView).Path, "debug file named in the program");

            byte[] pdbBytes = await File.ReadAllBytesAsync(Path.Combine(folder, Name + ".pdb"), cancellationToken).ConfigureAwait(false);
            using MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdbBytes));
            MetadataReader pdb = provider.GetMetadataReader();

            Check.SameItems(["hello.agni"], pdb.Documents.Select(h => pdb.GetString(pdb.GetDocument(h).Name)), "source files");
            var lines = new List<int>();
            foreach (MethodDebugInformationHandle handle in pdb.MethodDebugInformation)
            {
                lines.AddRange(pdb.GetMethodDebugInformation(handle).GetSequencePoints().Select(static p => p.StartLine));
            }

            Check.SameItems([2, 3], lines, "source lines a debugger can stop on");
            Check.SameItems(["total"], pdb.LocalVariables.Select(h => pdb.GetString(pdb.GetLocalVariable(h).Name)), "local values a debugger can show");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    internal static async Task WriteHelloAsync(string folder, CancellationToken cancellationToken)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(Name), typeof(object).Assembly);
        ModuleBuilder module = assembly.DefineDynamicModule(Name);
        var document = module.DefineDocument("hello.agni", Guid.Empty, Guid.Empty, Guid.Empty);
        TypeBuilder type = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        MethodBuilder main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);

        ILGenerator il = main.GetILGenerator();
        LocalBuilder total = il.DeclareLocal(typeof(long));
        total.SetLocalSymInfo("total");
        il.MarkSequencePoint(document, 2, 5, 2, 23);
        il.Emit(OpCodes.Ldc_I8, 40L);
        il.Emit(OpCodes.Ldc_I8, 2L);
        il.Emit(OpCodes.Add_Ovf);
        il.Emit(OpCodes.Stloc, total);
        il.MarkSequencePoint(document, 3, 5, 3, 17);
        il.Emit(OpCodes.Ldstr, "hello from Agni phase 0: ");
        il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.Write), [typeof(string)])!);
        il.Emit(OpCodes.Ldloc, total);
        il.Emit(OpCodes.Call, typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(long)])!);
        il.Emit(OpCodes.Ret);

        type.CreateType();
        await Emitted.SaveAsync(assembly, main, folder, Name, cancellationToken).ConfigureAwait(false);
    }
}
