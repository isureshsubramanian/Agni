using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingKit
{
    public const string MathBlock = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Sqrt(x: Float) -> Float\n    fn Abs(n: Int) -> Int\n}\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F07-foreign", "Samples", "binding-" + name + ".agni");

    public static async Task<CheckedFile> CheckAsync(string text, CancellationToken cancellationToken, string path = "binding.agni")
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        return Checker.Check(Parser.Parse(new SourceFile(path, text)), references);
    }

    public static async Task<Diagnostic> RejectedWithAsync(string text, DiagnosticCodeInfo code, CancellationToken cancellationToken)
    {
        CheckedFile file = await CheckAsync(text, cancellationToken).ConfigureAwait(false);
        Diagnostic[] all = [.. file.AllDiagnostics];
        Check.True(
            all.Length == 1 && all[0].Code == code.Code,
            $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(all));
        return all[0];
    }

    public static async Task<CheckedFile> AcceptedAsync(string text, CancellationToken cancellationToken, string path = "binding.agni")
    {
        CheckedFile file = await CheckAsync(text, cancellationToken, path).ConfigureAwait(false);
        Check.True(!file.AllDiagnostics.Any(), "expected no diagnostics but got:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return file;
    }

    public static async Task<CoreKit.Run> InterpretAsync(string text, string path, CancellationToken cancellationToken)
    {
        CheckedFile file = await AcceptedAsync(text, cancellationToken, path).ConfigureAwait(false);
        CoreProgram program = CoreLowering.Lower(file);
        using var output = new StringWriter();
        output.NewLine = "\n";
        CoreRunResult result = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        return new CoreKit.Run(result, output.ToString());
    }

    public static async Task SameEverywhereAsync(
        string name,
        string text,
        string expectedOutput,
        int expectedExitCode,
        string? expectedStop,
        CancellationToken cancellationToken)
    {
        string fileName = name + ".agni";
        CoreKit.Run interpreted = await InterpretAsync(text, fileName, cancellationToken).ConfigureAwait(false);
        Check.Equal(expectedOutput, interpreted.Output.ReplaceLineEndings("\n"), name + ": what the interpreter printed");
        Check.Equal(expectedExitCode, interpreted.Result.ExitCode ?? -1, name + ": interpreter exit code. " + interpreted.Result.StopMessage);
        Check.Equal(expectedStop is null ? null : expectedStop + "\n", interpreted.Result.StopMessage, name + ": interpreter stop message");

        using CodeGenKit kit = CodeGenKit.Open(name);
        ProcessResult run = await kit.CompileAndRunAsync(text, fileName, cancellationToken).ConfigureAwait(false);
        Check.Equal(expectedOutput, run.Output, name + ": what the compiled program printed");
        Check.Equal(expectedExitCode, run.ExitCode, name + ": compiled exit code. " + run.Error);
        Check.Equal(expectedStop is null ? string.Empty : expectedStop + "\n", run.Error, name + ": compiled stop message");
    }

    public static string Quoted(string path) => path.Replace("\\", "\\\\", StringComparison.Ordinal);
}
