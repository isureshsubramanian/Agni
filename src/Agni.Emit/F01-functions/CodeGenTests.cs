using System.Globalization;
using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

public static class CodeGenTests
{
    public const string SelectorVariable = "AGNI_TEST_INDEX";

    public const int NoTestSelectedExitCode = 2;

    public static IReadOnlyList<string> CheckTestProgram(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return program.Main is null ? [] : CodeGenerator.CheckProgram(program);
    }

    public static string SelectorFor(int index) => index.ToString(CultureInfo.InvariantCulture);

    public static Outcome<ProgramWriter> Generate(CoreProgram program, ReferenceCatalog catalog, TargetProfile profile, string programName)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(catalog);
        IReadOnlyList<string> problems = CheckTestProgram(program);
        if (problems.Count != 0)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", problems));
        }

        Outcome<CodeGenLibrary> library = CodeGenLibrary.Open(catalog);
        if (!library.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", library.Problems));
        }

        Outcome<MethodTarget> readVariable = FindReadVariable(catalog);
        if (!readVariable.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", readVariable.Problems));
        }

        var writer = new ProgramWriter(catalog, profile, programName, new Version(1, 0, 0, 0));
        SourceDocument document = writer.AddDocument(Path.GetFullPath(program.Source.Path), program.Source.Text);
        ClassWriter type = writer.DefineStaticClass(string.Empty, programName);
        IReadOnlyDictionary<string, DataTypeWriter> data = DataTypes.Define(writer, type, program);
        var methods = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            NamedParameter[] parameters = [.. function.Parameters.Select(static p => new NamedParameter(p.Name, CodeGenBody.ParameterType(p)))];
            MethodWriter method = AsyncCode.DefineFunction(type, catalog, function, parameters);
            method.GenericParameterNames = [.. function.TypeParameters.Select(static t => t.Name)];
            method.IsAssemblyOnly = !function.IsPublic;
            methods.Add(function.Name, method);
        }

        var tests = new List<MethodWriter>();
        for (int i = 0; i < program.Tests.Count; i++)
        {
            string name = "$test" + SelectorFor(i);
            tests.Add(program.Tests[i].IsAsync
                ? type.DefineAsyncMethod(name, AsyncCode.TaskOf(catalog, ClrType.Void), [])
                : type.DefineMethod(name, ClrType.Void, []));
        }

        var runtime = new RuntimeData(catalog, data);
        Outcome<IReadOnlyDictionary<string, MethodWriter>> wrappers = ForeignWrappers.Define(program, catalog, library.Value, type, runtime);
        if (!wrappers.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", wrappers.Problems));
        }

        var context = new CodeGenContext(program, document, library.Value, methods) { ForeignWrappers = wrappers.Value, Data = data, Catalog = catalog, Runtime = runtime };
        foreach (CoreFunction function in program.Functions)
        {
            new CodeGenBody(context, function, methods[function.Name]).Write();
        }

        for (int i = 0; i < program.Tests.Count; i++)
        {
            new CodeGenBody(context, program.Tests[i], tests[i]).Write();
        }

        MethodWriter entry = type.DefineMethod("Main", ClrType.ExitCode, []);
        LocalSlot selected = entry.DeclareLocal(ClrType.AgniText, null);
        entry.LoadText(SelectorVariable);
        entry.Call(readVariable.Value);
        entry.StoreLocal(selected);
        for (int i = 0; i < tests.Count; i++)
        {
            CodeLabel next = entry.DefineLabel();
            entry.LoadLocal(selected);
            entry.LoadText(SelectorFor(i));
            entry.Call(library.Value.TextEquals);
            entry.Branch(ILOpCode.Brfalse, next);
            entry.Call(tests[i]);
            if (program.Tests[i].IsAsync)
            {
                AsyncCode.WriteWaitForTest(entry, catalog);
            }

            entry.LoadInt32(0);
            entry.Return();
            entry.MarkLabel(next);
        }

        entry.LoadInt32(NoTestSelectedExitCode);
        entry.Return();
        writer.SetEntryPoint(entry);
        return Outcome.Ok(writer);
    }

    private static Outcome<MethodTarget> FindReadVariable(ReferenceCatalog catalog)
    {
        Outcome<ClrType> environment = catalog.FindType("System.Environment");
        return environment.Succeeded
            ? catalog.FindMethod(environment.Value, "GetEnvironmentVariable", [ClrType.AgniText])
            : Outcome.Failed<MethodTarget>(string.Join(" ", environment.Problems));
    }
}
