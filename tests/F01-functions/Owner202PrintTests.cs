using Agni.Core;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class Owner202PrintTests
{
    [Test]
    private static async Task Print_uses_line_feeds_in_both_execution_modes(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Interpreted print ends each line with a line feed whatever the writer uses",
                static async cancellationToken =>
                {
                    CoreProgram program = CoreKit.Lower("fn main() {\n    print(\"one\")\n    print(\"two\")\n}\n");
                    using var output = new StringWriter();
                    output.NewLine = "\r\n";
                    CoreRunResult result = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.Finished, result.Outcome, "outcome");
                    Check.Equal("one\ntwo\n", output.ToString(), "D-202: print writes a line feed on every system");
                }),
            (
                "Compiled print ends each line with a line feed",
                static async cancellationToken =>
                {
                    using CodeGenKit kit = CodeGenKit.Open("d202-print");
                    ProgramFiles files = await kit.CompileOrFailAsync("fn main() {\n    print(\"one\")\n    print(\"\")\n    print(\"two\")\n}\n", "print.agni", cancellationToken).ConfigureAwait(false);
                    ProcessResult run = await ProcessRun
                        .RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], kit.Folder, environment: null, cancellationToken)
                        .ConfigureAwait(false);
                    Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
                    Check.Equal("one\n\ntwo\n", run.Output, "D-202: the raw output, not normalised");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
