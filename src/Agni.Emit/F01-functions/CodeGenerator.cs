using Agni.Core;

namespace Agni.Emit;

public static class CodeGenerator
{
    public static string ProgramNameFor(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        string name = Path.GetFileNameWithoutExtension(fileName);
        return string.IsNullOrWhiteSpace(name) ? "program" : name;
    }

    public static string? LibraryNameClash(string programName, ReferenceCatalog references)
    {
        ArgumentNullException.ThrowIfNull(programName);
        ArgumentNullException.ThrowIfNull(references);
        LibraryIdentity? clash = references.Libraries.FirstOrDefault(l => string.Equals(l.Name, programName, StringComparison.OrdinalIgnoreCase));
        return clash is null
            ? null
            : $"A program cannot be named like the .NET library '{clash.Name}'. Rename the file.";
    }

    public static IReadOnlyList<string> CheckProgram(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var problems = new List<string>();
        CoreFunction? main = program.Main;
        if (main is null)
        {
            problems.Add("The program has no 'fn main()', so there is nowhere for it to start.");
        }
        else if (main.Parameters.Count != 0 || main.ReturnType.Kind is not (CoreTypeKind.Nothing or CoreTypeKind.IntType))
        {
            problems.Add("'main' must be written 'fn main()' or 'fn main() -> Int', with or without 'async'.");
        }

        return problems;
    }

    public static Outcome<ProgramWriter> Generate(CoreProgram program, ReferenceCatalog catalog, TargetProfile profile, string programName)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(catalog);
        IReadOnlyList<string> problems = CheckProgram(program);
        if (problems.Count != 0)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", problems));
        }

        Outcome<CodeGenLibrary> library = CodeGenLibrary.Open(catalog);
        if (!library.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", library.Problems));
        }

        var writer = new ProgramWriter(catalog, profile, programName, new Version(1, 0, 0, 0));
        SourceDocument document = writer.AddDocument(Path.GetFullPath(program.Source.Path), program.Source.Text);
        ClassWriter type = writer.DefineStaticClass(string.Empty, programName);
        IReadOnlyDictionary<string, DataTypeWriter> data = DataTypes.Define(writer, type, program);
        (Dictionary<string, MethodWriter> methods, Dictionary<string, MethodWriter> entries) = CodeGenBody.DefineFunctions(type, catalog, program);

        var runtime = new RuntimeData(catalog, data);
        Outcome<IReadOnlyDictionary<string, MethodWriter>> wrappers = ForeignWrappers.Define(program, catalog, library.Value, type, runtime);
        if (!wrappers.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", wrappers.Problems));
        }

        var context = new CodeGenContext(program, document, library.Value, methods) { ForeignWrappers = wrappers.Value, Data = data, Catalog = catalog, Runtime = runtime, Entries = entries };
        CodeGenBody.WriteFunctions(context, entries);

        CoreFunction main = program.Main!;
        if (main.IsAsync && main.ReturnType.Kind != CoreTypeKind.IntType)
        {
            AsyncCode.WriteEntry(type, catalog, library.Value, methods[main.Name], writer);
        }
        else if (main.ReturnType.Kind == CoreTypeKind.IntType)
        {
            MethodWriter entry = type.DefineMethod("Main", ClrType.ExitCode, []);
            Agni.Runtime.SourceLocation at = program.Locate(main.NameSpan);
            entry.Call(library.Value.UseUtf8);
            entry.Call(methods[main.Name]);
            if (main.IsAsync)
            {
                AsyncCode.WriteWaitForExitCode(entry, catalog);
            }

            entry.LoadText(main.Name);
            entry.LoadText(at.File);
            entry.LoadInt32(at.Line);
            entry.LoadInt32(at.Column);
            entry.NewObject(library.Value.NewSourceLocation);
            entry.Call(library.Value.ExitCode);
            entry.Return();
            writer.SetEntryPoint(entry);
        }
        else
        {
            MethodWriter entry = type.DefineMethod("Main", ClrType.Void, []);
            entry.Call(library.Value.UseUtf8);
            entry.Call(methods[main.Name]);
            entry.Return();
            writer.SetEntryPoint(entry);
        }

        return Outcome.Ok(writer);
    }

    internal static bool IsFunctionValue(ClrType type) =>
        (type.Kind == ClrTypeKind.Named && type.Key == "System.Action")
        || (type.Kind == ClrTypeKind.GenericInstance && type.Element!.Namespace == "System" && (type.Element.Name.StartsWith("Func`", StringComparison.Ordinal) || type.Element.Name.StartsWith("Action`", StringComparison.Ordinal)))
        || OwnDelegates.IsOwn(type)
        || (type.Kind == ClrTypeKind.Array && type.Element!.Equals(ClrType.AnyObject));

    internal static ClrType DelegateOf(CoreType type)
    {
        CoreType result = type.Arguments[^1];
        ClrType[] parameters = [.. type.Arguments.Take(type.Arguments.Count - 1).Select(ClrTypeOf)];
        bool action = result.Kind == CoreTypeKind.Nothing;
        ClrType[] arguments = action ? parameters : [.. parameters, ClrTypeOf(result)];
        if (arguments.Length == 0)
        {
            return ClrType.Runtime("System", "Action");
        }

        if (parameters.Length > OwnDelegates.LargestBuiltIn)
        {
            return ClrType.GenericInstance(OwnDelegates.Definition(action, parameters.Length), arguments);
        }

        string name = (action ? "Action`" : "Func`") + arguments.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ClrType.GenericInstance(ClrType.Runtime("System", name), arguments);
    }

    internal static ClrType ClrTypeOf(CoreType type) => type.Kind switch
    {
        CoreTypeKind.IntType => ClrType.AgniInt,
        CoreTypeKind.FloatType => ClrType.AgniFloat,
        CoreTypeKind.Bool => ClrType.AgniBool,
        CoreTypeKind.Text => ClrType.AgniText,
        CoreTypeKind.Byte => ClrType.AgniByte,
        CoreTypeKind.Choice when CoreBuiltInData.IsOption(type) => RuntimeData.OptionOf(type),
        CoreTypeKind.Choice when CoreBuiltInData.IsResult(type) => RuntimeData.ResultOf(type),
        CoreTypeKind.Record or CoreTypeKind.Choice => DataTypes.ClrTypeOf(type),
        CoreTypeKind.Seq => RuntimeData.Generic("AgniSequence", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.List => RuntimeData.Generic("AgniList", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.Map => RuntimeData.Generic("AgniMap", ClrTypeOf(type.Arguments[0]), ClrTypeOf(type.Arguments[1])),
        CoreTypeKind.TypeParameter => ClrType.MethodParameter(type.Position),
        CoreTypeKind.Set => RuntimeData.Generic("AgniSet", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.Function => DelegateOf(type),
        CoreTypeKind.Started => AsyncCode.StartedOf(type),
        CoreTypeKind.Captures => ClrType.ArrayOf(ClrType.FromPrimitive(System.Reflection.Metadata.PrimitiveTypeCode.Object)),
        _ => ClrType.Void,
    };
}

internal sealed record CodeGenContext(
    CoreProgram Program,
    SourceDocument Document,
    CodeGenLibrary Library,
    IReadOnlyDictionary<string, MethodWriter> Methods)
{
    public IReadOnlyDictionary<string, MethodWriter> ForeignWrappers { get; init; } = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, DataTypeWriter> Data { get; init; } = new Dictionary<string, DataTypeWriter>(StringComparer.Ordinal);

    public ReferenceCatalog? Catalog { get; init; }

    public RuntimeData Runtime { get; init; } = null!;

    public IReadOnlyDictionary<string, MethodWriter> Entries { get; init; } = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);

    private IReadOnlySet<string>? keepsChecks;

    private IReadOnlySet<CoreType>? leaving;

    public MethodWriter FunctionValueTarget(CoreFunctionValue made) =>
        Entries.TryGetValue(made.Function, out MethodWriter? entry) && LeavingFunctions.Leaves(leaving ??= LeavingFunctions.From(Program), made.Type)
            ? entry
            : Methods[made.Function];

    public bool MayComeFromDotNet(CoreType function) => LeavingFunctions.Leaves(leaving ??= LeavingFunctions.From(Program), function);

    public bool KeepsChecks(string function) => (keepsChecks ??= CheckedReach.From(Program)).Contains(function);
}
