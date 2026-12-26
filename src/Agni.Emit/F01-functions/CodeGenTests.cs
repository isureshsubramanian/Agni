using System.Globalization;
using System.Reflection.Metadata;
using Agni.Core;
using Agni.Diagnostics;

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

        Outcome<MethodTarget> databaseStart = DatabaseTestCode.FindStart(catalog);
        if (!databaseStart.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", databaseStart.Problems));
        }

        var writer = new ProgramWriter(catalog, profile, programName, new Version(1, 0, 0, 0));
        var classes = new Dictionary<string, ClassWriter>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, SourceFile> sources = program.Modules?.Sources
            ?? new Dictionary<string, SourceFile>(StringComparer.Ordinal) { [programName] = program.Source };
        foreach ((string module, SourceFile source) in sources)
        {
            SourceDocument document = writer.AddDocument(DocumentPaths.Root + CoreProgram.ShownPath(source), source.Text);
            classes.Add(module, writer.DefineStaticClass(string.Empty, module, document));
        }

        ClassWriter type = classes[program.Modules is null ? programName : CodeGenerator.ProgramNameFor(program.Source.Path)];
        Outcome<IReadOnlyDictionary<string, MethodTarget>> imports = LibraryLinks.Resolve(program, writer);
        if (!imports.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", imports.Problems));
        }

        IReadOnlyDictionary<string, DataTypeWriter> data = DataTypes.Define(writer, type, program, program.Modules is null ? null : classes);
        (Dictionary<string, MethodWriter> methods, Dictionary<string, MethodWriter> entries) =
            CodeGenBody.DefineFunctions(type, catalog, program, program.Modules is null ? null : classes);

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

        var shownPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        string RuntimePath(SourceFile source)
        {
            if (!shownPaths.TryGetValue(source.Path, out string? shown))
            {
                shown = CoreProgram.ShownPath(source);
                shownPaths.Add(source.Path, shown);
            }

            return shown;
        }

        var context = new CodeGenContext(program, type.Document!, library.Value, methods, RuntimePath) { ForeignWrappers = wrappers.Value, Data = data, Catalog = catalog, Runtime = runtime, Entries = entries };
        InterfaceWriter.Define(writer, context);
        CodeGenBody.WriteFunctions(context, entries, imports.Value);
        if (WebTestCode.IsUsed(program))
        {
            WebEntry.Write(context, writer, type);
        }

        PersonalTableWriter.Write(context, writer, type);

        for (int i = 0; i < program.Tests.Count; i++)
        {
            new CodeGenBody(context, program.Tests[i], tests[i]).Write();
        }

        MethodWriter entry = type.DefineMethod("Main", ClrType.ExitCode, []);
        LocalSlot selected = entry.DeclareLocal(ClrType.AgniText, null);
        entry.Call(databaseStart.Value);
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
