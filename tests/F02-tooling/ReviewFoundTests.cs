using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class ReviewFoundTests
{
    [Test(FullGate = true)]
    private static Task Run_handles_deep_expression_and_branch_chains(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("run of a long sum ends cleanly without a stack overflow", Run_of_a_long_sum_ends_cleanly_without_a_stack_overflow),
                ("run of a long else if chain ends cleanly without a stack", Run_of_a_long_else_if_chain_ends_cleanly_without_a_stack_overflow),
                ("run of many prefix operators ends cleanly", ReviewCliMessageTests.Run_of_many_prefix_operators_ends_cleanly),
                ("D-206 long sum and long else-if chain", ReviewCliMessageTests.D206_a_ten_thousand_term_sum_and_a_two_thousand_branch_else_if_compile_and_run),
            ],
            cancellationToken);

    private static async Task Run_of_a_long_sum_ends_cleanly_without_a_stack_overflow(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-long-sum");
        string sum = string.Join(" + ", Enumerable.Repeat("1", 3000));
        await kit.WriteAsync("sum.agni", "fn main() {\n    let x = " + sum + "\n    print(\"{x}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "sum.agni").ConfigureAwait(false);
        Check.DoesNotContain("Stack overflow", result.Error + result.Output);
        Check.True(result.ExitCode is 0 or 1, "agni run ends with 0 or 1, not a crash; it gave " + result.ExitCode);
    }

    private static async Task Run_of_a_long_else_if_chain_ends_cleanly_without_a_stack_overflow(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-else-if");
        var text = new System.Text.StringBuilder("fn main() {\n    let x = 5\n    if x == 0 {\n        print(\"0\")\n    }");
        for (int i = 1; i < 4000; i++)
        {
            text.Append(" else if x == ").Append(i).Append(" {\n        print(\"").Append(i).Append("\")\n    }");
        }

        text.Append(" else {\n        print(\"none\")\n    }\n}\n");
        await kit.WriteAsync("chain.agni", text.ToString(), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "chain.agni").ConfigureAwait(false);
        Check.DoesNotContain("Stack overflow", result.Error + result.Output);
        Check.True(result.ExitCode is 0 or 1, "agni run ends with 0 or 1, not a crash; it gave " + result.ExitCode);
    }

    internal static async Task Run_of_a_file_named_like_a_dotnet_library_does_not_crash(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "System", "Agni.Runtime", "System.Console" })
        {
            using CliKit kit = CliKit.Open("review-name-" + name.Replace('.', '-'));
            await kit.WriteAsync(name + ".agni", "fn main() {\n    print(\"ok\")\n}\n", cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "run", name + ".agni").ConfigureAwait(false);
            Check.DoesNotContain("Unhandled exception", result.Error);
            Check.True(
                result.ExitCode == 0 ? result.Output == "ok\n" : result.ExitCode is 1 or 2,
                name + ".agni: either the program runs and prints ok, or agni refuses the name with a message; exit " + result.ExitCode + ", error: " + result.Error);
        }
    }

    internal static async Task Formatter_keeps_a_line_break_after_greater_than_and_shift_right(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Input = "fn main() {\n    let a = 2\n    let d = a >\n        1\n    let e = a >>\n        1\n    let f = a <<\n        1\n    print(\"{d} {e} {f}\")\n}\n";
        FormatterKit.Same(Input, Input);
    }
}
