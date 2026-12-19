using Agni.Core;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class Owner202PrintTests
{
    [Test]
    private static async Task Interpreted_print_ends_each_line_with_a_line_feed_whatever_the_writer_uses(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn main() {\n    print(\"one\")\n    print(\"two\")\n}\n");
        using var output = new StringWriter();
        output.NewLine = "\r\n";
        CoreRunResult result = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, result.Outcome, "outcome");
        Check.Equal("one\ntwo\n", output.ToString(), "D-202: print writes a line feed on every system");
    }

    [Test]
    private static async Task Compiled_print_ends_each_line_with_a_line_feed(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("d202-print");
        ProgramFiles files = await kit.CompileOrFailAsync("fn main() {\n    print(\"one\")\n    print(\"\")\n    print(\"two\")\n}\n", "print.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], kit.Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("one\n\ntwo\n", run.Output, "D-202: the raw output, not normalised");
    }
}
