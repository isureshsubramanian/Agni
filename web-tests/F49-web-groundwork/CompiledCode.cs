using System.Reflection;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Groundwork;

internal sealed class CompiledCode : IDisposable
{
    private readonly string _folder;
    private readonly Type[] _types;
    private readonly Dictionary<string, MethodInfo> _functions;

    private CompiledCode(string folder, string programPath)
    {
        _folder = folder;
        ProgramPath = programPath;
        _types = Assembly.LoadFrom(programPath).GetTypes();
        _functions = _types
            .Where(static type => !type.IsNested && !type.Name.StartsWith('<'))
            .SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .GroupBy(static method => method.Name, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.OrderByDescending(static method => method.IsPublic).First(), StringComparer.Ordinal);
    }

    public string ProgramPath { get; }

    public static async Task<CompiledCode> Compile(string name, string source, CancellationToken cancellationToken)
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");
        string folder = Directory.CreateTempSubdirectory("agni-web-").FullName;
        CompileResult result = await AgniCompiler
            .CompileAsync(source, name + ".agni", folder, TargetProfiles.Default, root, typeof(CheckedInt).Assembly.Location, cancellationToken)
            .ConfigureAwait(false);
        Check.True(result.Succeeded, DiagnosticText.Format(result.Diagnostics) + string.Join("\n", result.Problems));
        return new CompiledCode(folder, result.Files!.ProgramPath);
    }

    public static Task<CompiledCode> CompileHandlers(string name, string source, string[] handlers, CancellationToken cancellationToken) =>
        CompileHandlers(name, source, handlers, null, cancellationToken);

    public static async Task<CompiledCode> CompileHandlers(string name, string source, string[] handlers, DatabaseSettings? database, CancellationToken cancellationToken)
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");
        CheckedFile file = await ForeignCheck
            .CheckAsync(Parser.Parse(new SourceFile(name + ".agni", source)), TargetProfiles.Default, root, cancellationToken, database).ConfigureAwait(false);
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(file);
        program = program with { ProvedSafe = Verifier.VerifyForBuild(program, null, cancellationToken).ProvedSafe, Handlers = handlers };
        string folder = Directory.CreateTempSubdirectory("agni-web-").FullName;
        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(TargetProfiles.Default, root, [typeof(CheckedInt).Assembly.Location], cancellationToken).ConfigureAwait(false);
        using ReferenceCatalog references = catalog.Value;
        Outcome<ProgramWriter> writer = CodeGenerator.Generate(program, references, TargetProfiles.Default, name, allowLibrary: true);
        Check.True(writer.Succeeded, string.Join("\n", writer.Problems));
        ProgramFiles files = await writer.Value.SaveAsync(folder, cancellationToken).ConfigureAwait(false);
        return new CompiledCode(folder, files.ProgramPath);
    }

    public static string Sample(string name)
    {
        using Stream stream = typeof(CompiledCode).Assembly.GetManifestResourceStream("F49/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public object Make(string record, params object?[] fields) =>
        Activator.CreateInstance(_types.First(type => type.Name == record), fields)!;

    public object? Call(string function, params object?[] arguments) =>
        _functions[function].Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

    public int CodeSize(string function) => _functions[function].GetMethodBody()!.GetILAsByteArray()!.Length;

    public async Task CallAsync(string function, params object?[] arguments)
    {
        if (Call(function, arguments) is Task waiting)
        {
            await waiting.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }
}
