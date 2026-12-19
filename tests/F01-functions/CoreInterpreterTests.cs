using Agni.Core;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreInterpreterTests
{
    [Test(Smoke = true)]
    private static async Task Factorial_prints_and_then_stops_on_overflow_with_location(CancellationToken cancellationToken)
    {
        string text = await CoreKit.SampleAsync("factorial", cancellationToken).ConfigureAwait(false);
        CoreKit.Run run = await CoreKit.RunAsync(text, cancellationToken, path: "core-factorial.agni").ConfigureAwait(false);
        Check.Equal("2432902008176640000\n", run.Output, "printed before the stop");
        CoreKit.StoppedWith(
            run,
            "Agni stopped the program: whole-number overflow in 21 * 2432902008176640000 at core-factorial.agni:6:14");
    }

    [Test]
    private static async Task Loops_sample_prints_expected_lines(CancellationToken cancellationToken)
    {
        string text = await CoreKit.SampleAsync("loops", cancellationToken).ConfigureAwait(false);
        CoreKit.Run run = await CoreKit.RunAsync(text, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("25\n8\nnegative\nzero\npositive\n", run.Output, "output");
    }

    [Test]
    private static async Task Fizz_sample_runs_and_its_tests_pass(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(
            Path.Combine(Agni.Tests.Foundation.Repo.Root, "tests", "F01-functions", "Samples", "checker-fizz.agni"),
            cancellationToken).ConfigureAwait(false);
        CoreProgram program = CoreKit.Lower(text);
        using var output = new StringWriter { NewLine = "\n" };
        CoreRunResult main = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, main.Outcome, "main finishes");
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check.Equal(20, lines.Length, "twenty lines");
        Check.Equal("1,2,Fizz,4,Buzz", string.Join(",", lines.Take(5)), "first five");
        Check.Equal("FizzBuzz", lines[14], "fifteen");
        foreach (CoreFunction test in program.Tests)
        {
            CoreRunResult result = await CoreInterpreter.RunTestAsync(program, test.Name, output, null, cancellationToken).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Finished, result.Outcome, $"test '{test.Name}'. {result.StopMessage}");
        }
    }

    [Test]
    private static async Task A_failing_assert_in_a_test_stops_with_its_condition(CancellationToken cancellationToken)
    {
        string text = await CoreKit.SampleAsync("loops", cancellationToken).ConfigureAwait(false);
        CoreProgram program = CoreKit.Lower(text, "core-loops.agni");
        using var output = new StringWriter();
        CoreRunResult result = await CoreInterpreter.RunTestAsync(program, "a failing check", output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, result.Outcome, "outcome");
        Check.Equal(
            "Agni stopped the program: assert failed in sum_odd_below(10) == 26 at core-loops.agni:40:5\n",
            result.StopMessage,
            "message");
    }

    [Test]
    private static async Task Main_returning_int_sets_the_exit_code(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync("fn main() -> Int {\n    return 3\n}\n", cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, run.Result.Outcome, "outcome");
        Check.Equal(3, run.Result.ExitCode, "exit code");
    }

    [Test]
    private static async Task If_as_value_and_short_circuit_skip_the_other_side(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    let zero = 0\n    let a = false and 1 / zero == 0\n    let b = true or 1 / zero == 0\n    let c = if zero == 0 { 7 } else { 1 / zero }\n    print(\"{a} {b} {c}\")",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("false true 7\n", run.Output, "output");
    }

    [Test]
    private static async Task Interpolation_of_each_type(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    let n = -42\n    let x = 2.5\n    let ok = true\n    let name = \"tea\"\n    print(\"{n}|{x}|{ok}|{not ok}|{name}|\\{done\\}\")",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("-42|2.5|true|false|tea|{done}\n", run.Output, "output");
        CoreRunResult byteText = await CoreKit.CallAsync(
            "fn f(b: Byte) -> Text {\n    return \"{b}:{b.to_int() + 1}\"\n}\n", "f", [(byte)200], cancellationToken).ConfigureAwait(false);
        Check.Equal("200:201", byteText.Value, "a byte in text and converted");
    }

    [Test]
    private static async Task Decimals_print_by_D112_in_a_program(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    print(\"{3.0} {0.1} {1.5e20} {0.1 + 0.2} {1.0 / 3.0} {-0.0} {1.0 / 0.0}\")",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("3.0 0.1 1.5e20 0.30000000000000004 0.3333333333333333 -0.0 Infinity\n", run.Output, "output");
    }

    [Test]
    private static async Task Round_takes_halves_away_from_zero_on_both_signs(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    print(\"{2.5.round()} {-2.5.round()} {0.5.round()} {(-0.5).round()} {2.4.round()} {-2.6.round()} {7.to_float()}\")",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("3 -3 1 -1 2 -3 7.0\n", run.Output, "output");
    }

    [Test]
    private static async Task Round_of_not_a_number_or_huge_decimal_stops(CancellationToken cancellationToken)
    {
        CoreKit.Run nan = await CoreKit.RunMainAsync("    let x = 0.0 / 0.0\n    let _ = x.round()", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(nan, "Agni stopped the program: decimal does not fit in a whole number in (NaN).round() at core.agni:3:15");
        CoreKit.Run huge = await CoreKit.RunMainAsync("    let x = 9.3e18\n    let _ = x.round()", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(huge, "Agni stopped the program: decimal does not fit in a whole number in (9.3e18).round() at core.agni:3:15");
    }

    [Test]
    private static async Task Division_by_zero_stops_with_the_documented_message(CancellationToken cancellationToken)
    {
        CoreKit.Run divide = await CoreKit.RunMainAsync("    let zero = 0\n    let _ = 7 / zero", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(divide, "Agni stopped the program: division by zero in 7 / 0 at core.agni:3:15");
        CoreKit.Run remainder = await CoreKit.RunMainAsync("    var n = 7\n    n %= 0", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(remainder, "Agni stopped the program: division by zero in 7 % 0 at core.agni:3:7");
    }

    [Test]
    private static async Task Smallest_int_divided_or_negated_overflows(CancellationToken cancellationToken)
    {
        CoreKit.Run divide = await CoreKit.RunMainAsync(
            "    let m = -9223372036854775808\n    let _ = m / -1", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(divide, "Agni stopped the program: whole-number overflow in -9223372036854775808 / -1 at core.agni:3:15");
        CoreKit.Run negate = await CoreKit.RunMainAsync(
            "    let m = -9223372036854775808\n    let _ = -m", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(negate, "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at core.agni:3:13");
        CoreKit.Run subtract = await CoreKit.RunMainAsync(
            "    let m = -9223372036854775808\n    let _ = m - 1", cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(subtract, "Agni stopped the program: whole-number overflow in -9223372036854775808 - 1 at core.agni:3:15");
    }

    [Test]
    private static async Task Bit_operators_and_comparisons(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    print(\"{12 & 10} {12 | 10} {12 ^ 10} {~0} {1 << 4} {-16 >> 2} {2 < 3} {3.0 >= 3.0} {\"a\" == \"a\"} {\"a\" != \"b\"}\")",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("8 14 6 -1 16 -4 true true true true\n", run.Output, "output");
    }

    [Test]
    private static async Task Nan_is_not_equal_to_itself(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    let x = 0.0 / 0.0\n    print(\"{x == x} {x != x} {x < 1.0} {x >= 1.0}\")", cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("false true false false\n", run.Output, "output");
    }

    [Test]
    private static async Task Operands_run_left_to_right_even_around_statements(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn say(word: Text, n: Int) -> Int {\n    print(word)\n    return n\n}\n\nfn main() {\n    let total = say(\"one\", 1) + if true {\n        let two = say(\"two\", 2)\n        two\n    } else {\n        0\n    }\n    print(\"{total}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("one\ntwo\n3\n", run.Output, "output");
    }

    [Test]
    private static async Task A_runaway_loop_uses_up_the_step_budget(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunMainAsync(
            "    var n = 0\n    while true {\n        n += 1\n    }",
            cancellationToken,
            new CoreRunLimits { StepBudget = 1_000 }).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.OutOfSteps, run.Result.Outcome, "outcome");
        Check.Equal(null, run.Result.ExitCode, "no exit code");
        Check.Contains("1000 steps", run.Result.StopMessage ?? string.Empty);
        Check.Equal(1_001L, run.Result.Steps, "steps counted");
    }

    [Test]
    private static async Task Endless_recursion_stops_at_the_call_depth_limit(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn down(n: Int) -> Int {\n    return down(n + 1)\n}\n\nfn main() {\n    let _ = down(0)\n}\n",
            cancellationToken,
            new CoreRunLimits { MaxCallDepth = 500 }).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.TooDeep, run.Result.Outcome, "outcome");
        Check.Contains("500 deep", run.Result.StopMessage ?? string.Empty);
    }

    [Test]
    private static async Task A_running_loop_can_be_cancelled(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.LowerMain("    var n = 0\n    while true {\n        n += 1\n    }");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(50));
        using var output = new StringWriter();
        try
        {
            await CoreInterpreter.RunMainAsync(program, output, new CoreRunLimits { StepBudget = long.MaxValue }, cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Check.True(!cancellationToken.IsCancellationRequested, "the run itself was cancelled, not the test");
            return;
        }

        Check.Fail("an endless loop must end by cancellation");
    }

    [Test]
    private static async Task Call_runs_one_function_with_arguments(CancellationToken cancellationToken)
    {
        CoreRunResult result = await CoreKit.CallAsync(
            "fn mix(n: Int, x: Float) -> Float {\n    return n.to_float() * x\n}\n", "mix", [4L, 0.5], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, result.Outcome, "outcome");
        Check.Equal(2.0, result.Value, "value");
    }
}
