using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Emit;

public static class CodeGenerator
{
    public static string ProgramNameFor(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        string name = Path.GetFileNameWithoutExtension(fileName);
        return string.IsNullOrWhiteSpace(name) ? "program" : name;
    }

    public static string PublicRecordFunctionName(string qualifiedMember)
    {
        ArgumentNullException.ThrowIfNull(qualifiedMember);
        return qualifiedMember.Replace('.', '_');
    }

    public static string? NamespaceFor(string? projectName) =>
        string.IsNullOrEmpty(projectName) ? null : char.ToUpperInvariant(projectName[0]) + projectName[1..];

    public static bool IsNamespaceName(string name) =>
        name == PackageContractModule.WebLibrary || name is { Length: > 0 } && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static string? LibraryNameClash(string programName, ReferenceCatalog references)
    {
        ArgumentNullException.ThrowIfNull(programName);
        ArgumentNullException.ThrowIfNull(references);
        LibraryIdentity? clash = references.Libraries.FirstOrDefault(l => string.Equals(l.Name, programName, StringComparison.OrdinalIgnoreCase));
        return clash is null
            ? null
            : $"A program cannot be named like the .NET library '{clash.Name}'. Rename the file.";
    }

    public static string? FileNameProblem(string programName)
    {
        ArgumentNullException.ThrowIfNull(programName);
        if (programName.Any(char.IsControl))
        {
            return "The file name has a character that cannot be seen, so no program can be named like it. Rename the file.";
        }

        return ProgramWriter.HasForbiddenCharacter(programName)
            ? $"A program cannot be named '{programName}': the name must not have any of / \\ : * ? \" < > | ;. Rename the file."
            : null;
    }

    internal static string WrittenName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "?" : string.Concat(name.Select(static c => char.IsControl(c) ? '?' : c));

    public static IReadOnlyList<string> CheckProgram(CoreProgram program, bool allowLibrary = false)
    {
        ArgumentNullException.ThrowIfNull(program);
        var problems = new List<string>();
        CoreFunction? main = program.Main;
        if (main is null)
        {
            if (!allowLibrary)
            {
                problems.Add("The program has no 'fn main()', so there is nowhere for it to start.");
            }
        }
        else if (main.Parameters.Count != 0 || main.ReturnType.Kind is not (CoreTypeKind.Nothing or CoreTypeKind.IntType))
        {
            problems.Add("'main' must be written 'fn main()' or 'fn main() -> Int', with or without 'async'.");
        }

        return problems;
    }

    public static Outcome<ProgramWriter> Generate(CoreProgram program, ReferenceCatalog catalog, TargetProfile profile, string programName, bool allowLibrary = false,
        string? namespaceName = null, string? assemblyName = null, bool linksLibraries = false)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(catalog);
        IReadOnlyList<string> problems = CheckProgram(program, allowLibrary);
        if (problems.Count != 0)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", problems));
        }

        Outcome<CodeGenLibrary> library = CodeGenLibrary.Open(catalog);
        if (!library.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", library.Problems));
        }

        var writer = new ProgramWriter(catalog, profile, assemblyName ?? programName, new Version(1, 0, 0, 0)) { RootNamespace = namespaceName ?? string.Empty };
        var classes = new Dictionary<string, ClassWriter>(StringComparer.Ordinal);
        var shownPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        string ShownPath(SourceFile source)
        {
            if (!shownPaths.TryGetValue(source.Path, out string? shown))
            {
                shown = CoreProgram.ShownPath(source);
                shownPaths.Add(source.Path, shown);
            }

            return shown;
        }

        IReadOnlyDictionary<string, SourceFile> sources = program.Modules?.Sources
            ?? new Dictionary<string, SourceFile>(StringComparer.Ordinal) { [programName] = program.Source };
        foreach ((string module, SourceFile source) in sources)
        {
            SourceDocument document = writer.AddDocument(WrittenName(DocumentPaths.Root + ShownPath(source)), source.Text);
            classes.Add(module, writer.DefineStaticClass(writer.RootNamespace, WrittenName(module), document));
        }

        SourceFile host = program.Main is { } entryFunction ? program.SourceOf(entryFunction) : program.Source;
        ClassWriter type = classes[program.Modules is null ? programName : ProgramLoader.ModuleNameFor(host.Path)];
        Outcome<IReadOnlyDictionary<string, MethodTarget>> imports = LibraryLinks.Resolve(program, writer);
        if (!imports.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", imports.Problems));
        }

        IReadOnlyDictionary<string, DataTypeWriter> data = DataTypes.Define(writer, type, program, program.Modules is null ? null : classes);
        (Dictionary<string, MethodWriter> methods, Dictionary<string, MethodWriter> entries) =
            CodeGenBody.DefineFunctions(type, catalog, program, program.Modules is null ? null : classes);

        var runtime = new RuntimeData(catalog, data);
        Outcome<IReadOnlyDictionary<string, MethodWriter>> wrappers = ForeignWrappers.Define(program, catalog, library.Value, type, runtime);
        if (!wrappers.Succeeded)
        {
            return Outcome.Failed<ProgramWriter>(string.Join(" ", wrappers.Problems));
        }

        var context = new CodeGenContext(program, type.Document!, library.Value, methods, ShownPath) { ForeignWrappers = wrappers.Value, Data = data, Catalog = catalog, Runtime = runtime, Entries = entries, LinksLibraries = linksLibraries };
        InterfaceWriter.Define(writer, context);
        CodeGenBody.WriteFunctions(context, entries, imports.Value);

        if (program.Main is not { } main)
        {
            return Outcome.Ok(writer);
        }

        if (main.IsAsync && main.ReturnType.Kind != CoreTypeKind.IntType)
        {
            AsyncCode.WriteEntry(type, catalog, library.Value, methods[main.Name], writer);
        }
        else if (main.ReturnType.Kind == CoreTypeKind.IntType)
        {
            MethodWriter entry = type.DefineMethod("Main", ClrType.ExitCode, []);
            RuntimeLocation at = context.Locate(main.NameSpan);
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
        CoreTypeKind.ForeignObject => ClrType.AnyObject,
        CoreTypeKind.IntType => ClrType.AgniInt,
        CoreTypeKind.FloatType => ClrType.AgniFloat,
        CoreTypeKind.Bool => ClrType.AgniBool,
        CoreTypeKind.Text => ClrType.AgniText,
        CoreTypeKind.Byte => ClrType.AgniByte,
        CoreTypeKind.Choice when CoreBuiltInData.IsOption(type) => RuntimeData.OptionOf(type),
        CoreTypeKind.Choice when CoreBuiltInData.IsResult(type) => RuntimeData.ResultOf(type),
        CoreTypeKind.Record or CoreTypeKind.Choice or CoreTypeKind.Interface => DataTypes.ClrTypeOf(type),
        CoreTypeKind.Seq => RuntimeData.Generic("AgniSequence", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.List => RuntimeData.Generic("AgniList", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.Map => RuntimeData.Generic("AgniMap", ClrTypeOf(type.Arguments[0]), ClrTypeOf(type.Arguments[1])),
        CoreTypeKind.TypeParameter => ClrType.MethodParameter(type.Position),
        CoreTypeKind.Set => RuntimeData.Generic("AgniSet", ClrTypeOf(type.Arguments[0])),
        CoreTypeKind.Function => DelegateOf(type),
        CoreTypeKind.Started => AsyncCode.StartedOf(type),
        CoreTypeKind.Captures => ClrType.ArrayOf(ClrType.FromPrimitive(System.Reflection.Metadata.PrimitiveTypeCode.Object)),
        CoreTypeKind.Handle => HandleCode.Handle,
        CoreTypeKind.LibraryOpening => HandleCode.Opening,
        CoreTypeKind.LibraryAnswer => HandleCode.Answer,
        CoreTypeKind.LibraryValues => HandleCode.Values,
        CoreTypeKind.JsonInput => JsonCode.Input,
        CoreTypeKind.JsonOutput => JsonCode.Output,
        _ => ClrType.Void,
    };
}

internal sealed record CodeGenContext(
    CoreProgram Program,
    SourceDocument Document,
    CodeGenLibrary Library,
    IReadOnlyDictionary<string, MethodWriter> Methods,
    Func<SourceFile, string> RuntimePath)
{
    public IReadOnlyDictionary<string, MethodWriter> ForeignWrappers { get; init; } = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, DataTypeWriter> Data { get; init; } = new Dictionary<string, DataTypeWriter>(StringComparer.Ordinal);

    public ReferenceCatalog? Catalog { get; init; }

    public RuntimeData Runtime { get; init; } = null!;

    public IReadOnlyDictionary<string, MethodWriter> Entries { get; init; } = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);

    public bool LinksLibraries { get; init; }

    private IReadOnlySet<string>? keepsChecks;

    private IReadOnlySet<CoreType>? leaving;

    private IReadOnlySet<string>? callsItself;

    public RuntimeLocation Locate(TextSpan span)
    {
        CoreModuleSource? module = Program.ModuleAt(span);
        SourceFile source = module?.File ?? Program.Source;
        int offset = Math.Clamp(span.Start - (module?.Offset ?? 0), 0, source.Text.Length);
        LinePosition position = source.GetPosition(offset);
        return new RuntimeLocation(RuntimePath(source), position.Line, position.Column);
    }

    public MethodWriter FunctionValueTarget(CoreFunctionValue made) =>
        Entries.TryGetValue(made.Function, out MethodWriter? entry) && LeavingFunctions.Leaves(leaving ??= LeavingFunctions.From(Program), made.Type)
            ? entry
            : Methods[made.Function];

    public bool MayComeFromDotNet(CoreType function) => LeavingFunctions.Leaves(leaving ??= LeavingFunctions.From(Program), function);

    public bool CallsItself(string function) => (callsItself ??= CheckedReach.InCallCycles(Program)).Contains(function);

    public bool KeepsChecks(string function) => (keepsChecks ??= CheckedReach.From(Program)).Contains(function);
}
