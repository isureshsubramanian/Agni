using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Review3FoundTests
{
    [Test(FullGate = true)]
    private static Task Formatting_preserves_operator_line_breaks(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("operator line break inside parentheses", Formatter_keeps_a_break_after_an_operator_inside_parentheses),
                ("formatter keeps a break before a dot inside parentheses", Formatter_keeps_a_break_before_a_dot_inside_parentheses),
                ("line breaks after greater-than and shift-right", ReviewFoundTests.Formatter_keeps_a_line_break_after_greater_than_and_shift_right),
            ],
            cancellationToken);

    private static async Task Formatter_keeps_a_break_after_an_operator_inside_parentheses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Input = "fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n";
        FormatterKit.Same(Input, Input);
    }

    private static async Task Formatter_keeps_a_break_before_a_dot_inside_parentheses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Input = "fn main() {\n    let b = (a\n        .to_float())\n}\n";
        FormatterKit.Same(Input, Input);
    }

    [Test(FullGate = true)]
    private static async Task Agni_run_passes_the_program_output_on_as_utf8_with_line_feeds(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review3-run-bytes");
        await kit.WriteAsync("bytes.agni", "fn main() {\n    print(\"caf\u00e9 \u2713\")\n    print(\"two\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [Agni.Program, "run", "bytes.agni"], kit.Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("caf\u00e9 \u2713\ntwo\n", run.Output, "the program's bytes, unchanged (D-201)");
    }
}
