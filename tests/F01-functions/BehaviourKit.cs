using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class BehaviourKit
{
    public static async Task SameAsInterpreterAsync(
        string name,
        string source,
        string expectedOutput,
        int expectedExitCode,
        string? expectedStop,
        CancellationToken cancellationToken)
    {
        string fileName = name + ".agni";
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: fileName).ConfigureAwait(false);
        Check.Equal(expectedOutput, interpreted.Output, name + ": what the interpreter printed");
        Check.Equal(expectedExitCode, interpreted.Result.ExitCode ?? -1, name + ": interpreter exit code. " + interpreted.Result.StopMessage);
        Check.Equal(expectedStop is null ? null : expectedStop + "\n", interpreted.Result.StopMessage, name + ": interpreter stop message");

        using CodeGenKit kit = CodeGenKit.Open(name);
        ProcessResult run = await kit.CompileAndRunAsync(source, fileName, cancellationToken).ConfigureAwait(false);
        Check.Equal(expectedOutput, run.Output, name + ": what the compiled program printed");
        Check.Equal(expectedExitCode, run.ExitCode, name + ": compiled exit code. " + run.Error);
        Check.Equal(expectedStop is null ? string.Empty : expectedStop + "\n", run.Error, name + ": compiled stop message");
    }

    public static async Task<object?> CallCompiledAsync(
        string name,
        string source,
        string function,
        object[] arguments,
        CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            Type type = program.GetType(name) ?? throw new CheckFailedException($"the program has no class '{name}'");
            MethodInfo method = type.GetMethod(function, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new CheckFailedException($"the class '{name}' has no method '{function}'");
            return method.Invoke(null, arguments);
        }
        finally
        {
            context.Unload();
        }
    }

    public static async Task<object?> CallInterpretedAsync(string source, string function, object[] arguments, CancellationToken cancellationToken)
    {
        CoreRunResult result = await CoreKit.CallAsync(source, function, arguments, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, result.Outcome, "interpreter outcome. " + result.StopMessage);
        return result.Value;
    }
}
