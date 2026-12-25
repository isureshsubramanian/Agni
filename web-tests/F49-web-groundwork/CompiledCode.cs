using System.Reflection;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Web.Tests.Groundwork;

internal sealed class CompiledCode : IDisposable
{
    private readonly string _folder;
    private readonly Dictionary<string, MethodInfo> _functions;

    private CompiledCode(string folder, string programPath)
    {
        _folder = folder;
        ProgramPath = programPath;
        _functions = Assembly.LoadFrom(programPath).GetTypes()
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

    public object? Call(string function, params object?[] arguments) =>
        _functions[function].Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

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
