using System.Reflection.Metadata;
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
            problems.Add("'main' must be written 'fn main()' or 'fn main() -> Int' (D-130).");
        }

        foreach (CoreFunction function in program.Functions)
        {
            if (function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Byte) || function.ReturnType.Kind == CoreTypeKind.Byte)
            {
                problems.Add("The function '" + function.Name + "' takes or gives back a Byte; the program writer cannot write Byte parameters or results yet.");
            }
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
        SourceDocument document = writer.AddDocument(program.Source.Path, program.Source.Text);
        ClassWriter type = writer.DefineStaticClass(string.Empty, programName);
        var methods = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            NamedParameter[] parameters = [.. function.Parameters.Select(static p => new NamedParameter(p.Name, ClrTypeOf(p.Type)))];
            methods.Add(function.Name, type.DefineMethod(function.Name, ClrTypeOf(function.ReturnType), parameters));
        }

        var support = new CodeGenSupport(writer, library.Value);
        var context = new CodeGenContext(program, document, library.Value, support, methods);
        foreach (CoreFunction function in program.Functions)
        {
            new CodeGenBody(context, function, methods[function.Name]).Write();
        }

        CoreFunction main = program.Main!;
        if (main.ReturnType.Kind == CoreTypeKind.IntType)
        {
            MethodWriter entry = type.DefineMethod("Main", ClrType.ExitCode, []);
            entry.Call(methods[main.Name]);
            entry.Emit(ILOpCode.Conv_i4);
            entry.Return();
            writer.SetEntryPoint(entry);
        }
        else
        {
            writer.SetEntryPoint(methods[main.Name]);
        }

        return Outcome.Ok(writer);
    }

    internal static ClrType ClrTypeOf(CoreType type) => type.Kind switch
    {
        CoreTypeKind.IntType => ClrType.AgniInt,
        CoreTypeKind.FloatType => ClrType.AgniFloat,
        CoreTypeKind.Bool => ClrType.AgniBool,
        CoreTypeKind.Text => ClrType.AgniText,
        CoreTypeKind.Byte => ClrType.FromPrimitive(PrimitiveTypeCode.Byte),
        _ => ClrType.Void,
    };
}

internal sealed record CodeGenContext(
    CoreProgram Program,
    SourceDocument Document,
    CodeGenLibrary Library,
    CodeGenSupport Support,
    IReadOnlyDictionary<string, MethodWriter> Methods);
