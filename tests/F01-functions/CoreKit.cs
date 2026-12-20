using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreKit
{
    public static CheckedFile Checked(string text, string path = "core.agni") =>
        Checker.Check(Parser.Parse(new SourceFile(path, text)));

    public static CoreProgram Lower(string text, string path = "core.agni")
    {
        CheckedFile file = Checked(text, path);
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return CoreLowering.Lower(file);
    }

    public static CoreProgram LowerMain(string statements) => Lower("fn main() {\n" + statements + "\n}\n");

    public static string Printed(CoreProgram program, string function) =>
        CorePrinter.Print(program.FindFunction(function) ?? throw new CheckFailedException($"no function '{function}'"));

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F01-functions", "Samples", $"core-{name}.agni"), cancellationToken);

    public static async Task<Run> RunAsync(string text, CancellationToken cancellationToken, CoreRunLimits? limits = null, string path = "core.agni")
    {
        CoreProgram program = Lower(text, path);
        using var output = new StringWriter();
        output.NewLine = "\n";
        CoreRunResult result = await CoreInterpreter.RunMainAsync(program, output, limits, cancellationToken).ConfigureAwait(false);
        return new Run(result, output.ToString());
    }

    public static Task<Run> RunMainAsync(string statements, CancellationToken cancellationToken, CoreRunLimits? limits = null) =>
        RunAsync("fn main() {\n" + statements + "\n}\n", cancellationToken, limits);

    public static async Task<CoreRunResult> CallAsync(string text, string function, object[] arguments, CancellationToken cancellationToken)
    {
        CoreProgram program = Lower(text);
        using var output = new StringWriter();
        return await CoreInterpreter.CallAsync(program, function, arguments, output, null, cancellationToken).ConfigureAwait(false);
    }

    public static void Finished(Run run)
    {
        Check.Equal(CoreRunOutcome.Finished, run.Result.Outcome, "outcome. " + run.Result.StopMessage);
        Check.Equal(0, run.Result.ExitCode, "exit code");
    }

    public static void StoppedWith(Run run, string message)
    {
        Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "outcome");
        Check.Equal(70, run.Result.ExitCode, "exit code");
        Check.Equal(message, run.Result.StopMessage?.TrimEnd('\n'), "stop message");
    }

    internal sealed record Run(CoreRunResult Result, string Output);
}
