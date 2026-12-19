using Agni.Emit;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class Review3FoundTests
{
    private const string TwoLineAssert =
        "fn main() {\n    let total = 0\n    assert total > 0 and\n        total < 5\n}\n";

    private const string AssertWithComment =
        "fn main() {\n    let total = 0\n    assert total > 0 and " + "/" + "/ must be positive\n        total < 5\n}\n";

    private const string OneLineMessage =
        "Agni stopped the program: assert failed in total > 0 and total < 5 at core.agni:3:5";

    [Test(FullGate = true)]
    private static Task Multiline_assert_stop_messages(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("interpreted multiline assert", Interpreted_assert_over_two_lines_gives_a_one_line_stop_message),
                ("interpreted multiline assert with comment", Interpreted_assert_with_a_comment_inside_leaves_the_comment_out_of_the_stop_message),
                ("compiled multiline assert", Compiled_assert_over_two_lines_gives_a_one_line_stop_message),
            ],
            cancellationToken);

    private static async Task Interpreted_assert_over_two_lines_gives_a_one_line_stop_message(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(TwoLineAssert, cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(run, OneLineMessage);
    }

    private static async Task Interpreted_assert_with_a_comment_inside_leaves_the_comment_out_of_the_stop_message(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(AssertWithComment, cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(run, OneLineMessage);
    }

    private static async Task Compiled_assert_over_two_lines_gives_a_one_line_stop_message(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("review3-assert-lines");
        ProcessResult run = await kit.CompileAndRunAsync(TwoLineAssert, "core.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "exit code");
        Check.Equal(OneLineMessage + "\n", run.Error, "standard error");
    }

    [Test(FullGate = true)]
    private static async Task Compiled_program_writes_the_same_bytes_on_every_system(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("review3-bytes");
        ProgramFiles files = await kit
            .CompileOrFailAsync("fn main() {\n    print(\"caf\u00e9 \u2713\")\n    print(\"two\")\n}\n", "bytes.agni", cancellationToken)
            .ConfigureAwait(false);
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], kit.Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code");
        Check.Equal("caf\u00e9 \u2713\ntwo\n", run.Output, "standard output, line feeds only and UTF-8 (D-201)");
    }
}
