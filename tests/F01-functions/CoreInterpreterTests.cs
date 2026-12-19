using Agni.Core;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreInterpreterTests
{
    [Test]
    private static async Task Interpreted_program_results_and_stops(CancellationToken cancellationToken)
    {
        (string Label, string Source, bool IsMainBody, string Output)[] outputCases =
        [
            (
                "If as value and short circuit skip the other side",
                "    let zero = 0\n    let a = false and 1 / zero == 0\n    let b = true or 1 / zero == 0\n    let c = if zero == 0 { 7 } else { 1 / zero }\n    print(\"{a} {b} {c}\")",
                true,
                "false true 7\n"),
            (
                "Decimals print by D112 in a program",
                "    print(\"{3.0} {0.1} {1.5e20} {0.1 + 0.2} {1.0 / 3.0} {-0.0} {1.0 / 0.0}\")",
                true,
                "3.0 0.1 1.5e20 0.30000000000000004 0.3333333333333333 -0.0 Infinity\n"),
            (
                "Round takes halves away from zero on both signs",
                "    print(\"{2.5.round()} {-2.5.round()} {0.5.round()} {(-0.5).round()} {2.4.round()} {-2.6.round()} {7.to_float()}\")",
                true,
                "3 -3 1 -1 2 -3 7.0\n"),
            (
                "Bit operators and comparisons",
                "    print(\"{12 & 10} {12 | 10} {12 ^ 10} {~0} {1 << 4} {-16 >> 2} {2 < 3} {3.0 >= 3.0} {\"a\" == \"a\"} {\"a\" != \"b\"}\")",
                true,
                "8 14 6 -1 16 -4 true true true true\n"),
            (
                "Nan is not equal to itself",
                "    let x = 0.0 / 0.0\n    print(\"{x == x} {x != x} {x < 1.0} {x >= 1.0}\")",
                true,
                "false true false false\n"),
            (
                "Operands run left to right even around statements",
                "fn say(word: Text, n: Int) -> Int {\n    print(word)\n    return n\n}\n\nfn main() {\n    let total = say(\"one\", 1) + if true {\n        let two = say(\"two\", 2)\n        two\n    } else {\n        0\n    }\n    print(\"{total}\")\n}\n",
                false,
                "one\ntwo\n3\n"),
        ];
        await FunctionRows.RunAsync(
            outputCases,
            static row => row.Label,
            static async (row, token) =>
        {
            CoreKit.Run run = row.IsMainBody
                ? await CoreKit.RunMainAsync(row.Source, token).ConfigureAwait(false)
                : await CoreKit.RunAsync(row.Source, token).ConfigureAwait(false);
            CoreKit.Finished(run);
            Check.Equal(row.Output, run.Output, "output");
        },
            cancellationToken).ConfigureAwait(false);

        (string Label, (string Source, string Error)[] Stops)[] stopCases =
        [
            (
                "Round of not a number or huge decimal stops",
                [
                    (
                        "    let x = 0.0 / 0.0\n    let _ = x.round()",
                        "Agni stopped the program: decimal does not fit in a whole number in (NaN).round() at core.agni:3:15"),
                    (
                        "    let x = 9.3e18\n    let _ = x.round()",
                        "Agni stopped the program: decimal does not fit in a whole number in (9.3e18).round() at core.agni:3:15"),
                ]),
            (
                "Division by zero stops with the documented message",
                [
                    (
                        "    let zero = 0\n    let _ = 7 / zero",
                        "Agni stopped the program: division by zero in 7 / 0 at core.agni:3:15"),
                    ("    var n = 7\n    n %= 0", "Agni stopped the program: division by zero in 7 % 0 at core.agni:3:7"),
                ]),
            (
                "Smallest int divided or negated overflows",
                [
                    (
                        "    let m = -9223372036854775808\n    let _ = m / -1",
                        "Agni stopped the program: whole-number overflow in -9223372036854775808 / -1 at core.agni:3:15"),
                    (
                        "    let m = -9223372036854775808\n    let _ = -m",
                        "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at core.agni:3:13"),
                    (
                        "    let m = -9223372036854775808\n    let _ = m - 1",
                        "Agni stopped the program: whole-number overflow in -9223372036854775808 - 1 at core.agni:3:15"),
                ]),
        ];
        await FunctionRows.RunAsync(
            stopCases,
            static row => row.Label,
            static async (row, token) =>
        {
            foreach ((string source, string error) in row.Stops)
            {
                CoreKit.Run run = await CoreKit.RunMainAsync(source, token).ConfigureAwait(false);
                CoreKit.StoppedWith(run, error);
            }
        },
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Loops sample prints expected lines",
                static async cancellationToken =>
                {
                    string text = await CoreKit.SampleAsync("loops", cancellationToken).ConfigureAwait(false);
                    CoreKit.Run run = await CoreKit.RunAsync(text, cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("25\n8\nnegative\nzero\npositive\n", run.Output, "output");
                }),
            (
                "Fizz sample runs and its tests pass",
                static async cancellationToken =>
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
                }),
            (
                "A failing assert in a test stops with its condition",
                static async cancellationToken =>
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
                }),
            (
                "Main returning int sets the exit code",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync("fn main() -> Int {\n    return 3\n}\n", cancellationToken).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.Finished, run.Result.Outcome, "outcome");
                    Check.Equal(3, run.Result.ExitCode, "exit code");
                }),
            (
                "Interpolation of each type",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunMainAsync(
                        "    let n = -42\n    let x = 2.5\n    let ok = true\n    let name = \"tea\"\n    print(\"{n}|{x}|{ok}|{not ok}|{name}|\\{done\\}\")",
                        cancellationToken).ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal("-42|2.5|true|false|tea|{done}\n", run.Output, "output");
                    CoreRunResult byteText = await CoreKit.CallAsync(
                        "fn f(b: Byte) -> Text {\n    return \"{b}:{b.to_int() + 1}\"\n}\n", "f", [(byte)200], cancellationToken).ConfigureAwait(false);
                    Check.Equal("200:201", byteText.Value, "a byte in text and converted");
                }),
            (
                "A runaway loop uses up the step budget",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunMainAsync(
                        "    var n = 0\n    while true {\n        n += 1\n    }",
                        cancellationToken,
                        new CoreRunLimits { StepBudget = 1_000 }).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.OutOfSteps, run.Result.Outcome, "outcome");
                    Check.Equal(null, run.Result.ExitCode, "no exit code");
                    Check.Contains("1000 steps", run.Result.StopMessage ?? string.Empty);
                    Check.Equal(1_001L, run.Result.Steps, "steps counted");
                }),
            (
                "Endless recursion stops at the call depth limit",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync(
                        "fn down(n: Int) -> Int {\n    return down(n + 1)\n}\n\nfn main() {\n    let _ = down(0)\n}\n",
                        cancellationToken,
                        new CoreRunLimits { MaxCallDepth = 500 }).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.TooDeep, run.Result.Outcome, "outcome");
                    Check.Contains("500 deep", run.Result.StopMessage ?? string.Empty);
                }),
            (
                "A running loop can be cancelled",
                static async cancellationToken =>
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
                }),
            (
                "Call runs one function with arguments",
                static async cancellationToken =>
                {
                    CoreRunResult result = await CoreKit.CallAsync(
                        "fn mix(n: Int, x: Float) -> Float {\n    return n.to_float() * x\n}\n", "mix", [4L, 0.5], cancellationToken).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.Finished, result.Outcome, "outcome");
                    Check.Equal(2.0, result.Value, "value");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Factorial prints and then stops on overflow with location",
                static async cancellationToken =>
                {
                    string text = await CoreKit.SampleAsync("factorial", cancellationToken).ConfigureAwait(false);
                    CoreKit.Run run = await CoreKit.RunAsync(text, cancellationToken, path: "core-factorial.agni").ConfigureAwait(false);
                    Check.Equal("2432902008176640000\n", run.Output, "printed before the stop");
                    CoreKit.StoppedWith(
                        run,
                        "Agni stopped the program: whole-number overflow in 21 * 2432902008176640000 at core-factorial.agni:6:14");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
