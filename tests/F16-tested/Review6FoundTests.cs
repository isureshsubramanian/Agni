using Agni.Core;
using Agni.Fallbacks;
using Agni.Runtime;
using Agni.Tests.InLanguageTests;
using Agni.TestRunner;
using static Agni.Tests.Tested.GeneratedKit;

namespace Agni.Tests.Tested;

internal static class Review6FoundTests
{
    private static async Task<string> WriteAsync(TestKit kit, string name, string text, CancellationToken cancellationToken)
    {
        string path = Path.Combine(kit.Folder, name);
        await File.WriteAllTextAsync(path, text, cancellationToken).ConfigureAwait(false);
        return path;
    }

    [Test(FullGate = true)]
    private static Task Smaller_failing_inputs_preserve_requirements(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("smallest failure", A_failing_input_is_shrunk_to_the_smallest_one_that_still_fails),
                ("requires lines", A_shrunk_input_still_meets_the_requires_lines),
            ], cancellationToken);

    private static async Task A_failing_input_is_shrunk_to_the_smallest_one_that_still_fails(CancellationToken cancellationToken)
    {
        GeneratedReport report = await RunAsync(
            "fn below(x: Int) -> Int\n    ensures result < 1000\n{\n    return x\n}\n",
            cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "below", "below broke its promise ensures result < 1000");
        Check.Equal("1000", broken.FailingInput.Single().Text, "D-238: the failing input is shrunk to the smallest one that still fails");
        Check.Equal("below(1000)", broken.Call, "the saved call uses the shrunk input");
    }

    private static async Task A_shrunk_input_still_meets_the_requires_lines(CancellationToken cancellationToken)
    {
        GeneratedReport report = await RunAsync(
            "fn over(x: Int) -> Int\n    requires x > 5000\n    ensures result < 0\n{\n    return x\n}\n",
            cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "over", "over broke its promise ensures result < 0");
        Check.Equal("5001", broken.FailingInput.Single().Text, "D-238: shrinking stops at the smallest input that meets requires x > 5000 and still fails");
    }

    [Test(FullGate = true)]
    private static async Task The_seed_option_changes_the_seed_and_is_shown(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review6-seed");
        await WriteAsync(kit, "seed.agni", "fn below(x: Int) -> Int\n    ensures result < 1000\n{\n    return x\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "seed.agni", "--generated", "--seed", "7").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "D-238: '--seed' is accepted and the broken function is reported: " + result.Output + result.Error);
        Check.Contains("(seed 7, up to 100 inputs per function)", result.Output);
    }

    [Test(FullGate = true)]
    private static async Task A_function_that_reaches_dotnet_through_a_cycle_is_not_run(CancellationToken cancellationToken)
    {
        const string source =
            "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\n"
            + "fn a(n: Int) -> Int\n    ensures result >= 0\n{\n    if n > 0 {\n        return b(n - 1)\n    }\n    return c(n)\n}\n\n"
            + "fn b(n: Int) -> Int\n    ensures result >= 0\n{\n    return a(n)\n}\n\n"
            + "fn c(n: Int) -> Int {\n    return Max(n, 0)\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        Check.Equal(GeneratedOutcome.NotTested, Only(report, "a").Outcome, "a reaches .NET through c");
        GeneratedFunctionReport b = Only(report, "b");
        Check.Equal(GeneratedOutcome.NotTested, b.Outcome, "b reaches .NET through a and c, so it must not be run: " + b.Message);
        Check.Contains(".NET", b.Reason);
    }

    [Test(FullGate = true)]
    private static Task Saved_tests_use_the_correct_syntax_and_line_endings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("fieldless record", A_record_without_fields_is_written_without_brackets_in_the_saved_test),
                ("CRLF deduplication", A_saved_test_in_a_file_with_windows_line_endings_is_not_saved_twice),
            ], cancellationToken);

    private static async Task A_record_without_fields_is_written_without_brackets_in_the_saved_test(CancellationToken cancellationToken)
    {
        const string source =
            "record Empty {\n}\n\nfn e(x: Empty) -> Int\n    ensures result == 1\n{\n    return 0\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "e", "e broke its promise ensures result == 1");
        Check.Equal("e(Empty)", broken.Call, "'Empty()' does not compile (AGNI2104), so the test cannot be saved");
    }

    [Test(FullGate = true)]
    private static Task Generated_inputs_cover_range_and_choice_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("choice with more fields", A_choice_whose_ending_case_has_more_fields_is_still_generated),
                ("allowed range", A_function_wrong_on_most_of_its_allowed_range_is_caught),
            ], cancellationToken);

    private static async Task A_choice_whose_ending_case_has_more_fields_is_still_generated(CancellationToken cancellationToken)
    {
        const string source =
            "choice Expr { Neg(inner: Expr), Add(left: Int, right: Int) }\n\n"
            + "fn depth(e: Expr) -> Int\n    ensures result >= 0\n{\n    match e {\n        Neg(x) => return 1 + depth(x)\n        Add(a, b) => return 0\n    }\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        Survives(report, "depth");
    }

    private static async Task A_function_wrong_on_most_of_its_allowed_range_is_caught(CancellationToken cancellationToken)
    {
        const string source =
            "fn same(total: Int) -> Int\n    requires total >= 0 and total <= 1000\n    ensures result == total\n{\n    if total > 150 {\n        return 0\n    }\n    return total\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        Caught(report, "same", "same broke its promise ensures result == total");
    }

    private static async Task A_saved_test_in_a_file_with_windows_line_endings_is_not_saved_twice(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review6-crlf");
        string path = await WriteAsync(kit, "crlf.agni", "fn nothing() -> Int\r\n    ensures result == 1\r\n{\r\n    return 2\r\n}\r\n", cancellationToken).ConfigureAwait(false);
        ProcessResult first = await kit.AgniAsync(cancellationToken, "test", "crlf.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, first.ExitCode, "first run");
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, saved.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult second = await kit.AgniAsync(cancellationToken, "test", "crlf.agni", "--generated").ConfigureAwait(false);
        Check.Contains("already saved as a test in crlf.agni", second.Output);
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(!after.Contains("generated failing input 2", StringComparison.Ordinal), "the same test is saved twice: " + after);
    }

    [Test(FullGate = true)]
    private static Task Execution_limits_do_not_save_passing_tests(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("step budget", A_used_up_step_budget_is_not_saved_as_a_test_that_would_pass),
                ("call depth", A_call_depth_stop_is_not_saved_as_a_test_that_would_pass),
                ("text size", static async token =>
                {
                    CoreProgram program = Functions.CoreKit.Lower("fn bigger() -> Text { return \"\" }", "size.agni");
                    CoreFunction function = program.Functions.Single(f => f.Name == "bigger");
                    CoreJump returned = function.Body.OfType<CoreJump>().First(jump => jump.Value is not null);
                    const int pieceSize = 1 << 20;
                    var piece = new CoreConstant(CoreType.Text, new string('x', pieceSize), returned.Span);
                    var concat = new CorePrimitive(CoreOperation.Concat,
                        [.. Enumerable.Repeat<CoreExpression>(piece, SizeLimit.LargestText / pieceSize + 1)], CoreType.Text, returned.Span);
                    program = program with { Functions = [function with { Body = [returned with { Value = concat }] }] };

                    CoreRunResult run = await CoreInterpreter.CallAsync(program, function.Name, [], TextWriter.Null, null, token).ConfigureAwait(false);
                    Check.Equal(CoreRunOutcome.Stopped, run.Outcome, "concatenation past the compiled text size limit stops");
                    Check.Equal<int?>(ProgramStop.ExitCode, run.ExitCode, "size stop exit code");
                    Check.Contains("Agni stopped the program: a text would grow past 1,073,741,791 UTF-16 code units, the largest text Agni can hold at size.agni:", run.StopMessage ?? string.Empty);
                }),
            ], cancellationToken);

    private static async Task A_used_up_step_budget_is_not_saved_as_a_test_that_would_pass(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review6-budget");
        await WriteAsync(
            kit,
            "slow.agni",
            "fn slow(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result >= 0\n{\n    var total = 0\n    for i in 0..300000 {\n        total = total + 1\n    }\n    return total\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "slow.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, generated.ExitCode, "every input used up the budget, so the run fails");
        Check.True(
            !generated.Output.Contains("'agni test' repeats it", StringComparison.Ordinal),
            "the output must not promise that 'agni test' repeats a failure that a compiled run does not have: " + generated.Output);
        Check.Contains("TOO SLOW    slow  (input 1)", generated.Output);
        Check.Contains("used up its budget of 1,000,000 steps on this input, so it was not checked", generated.Output);
        Check.Contains("All 100 inputs tried were too slow, so nothing was checked.", generated.Output);
        string after = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "slow.agni"), cancellationToken).ConfigureAwait(false);
        Check.True(!after.Contains("generated failing input", StringComparison.Ordinal), "a test that passes under 'agni test' was saved: " + after);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "slow.agni").ConfigureAwait(false);
        Check.True(!again.Output.Contains("PASS", StringComparison.Ordinal), "no saved test pretends to repeat the failure: " + again.Output);
    }

    private static async Task A_call_depth_stop_is_not_saved_as_a_test_that_would_pass(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review6-depth");
        await WriteAsync(
            kit,
            "deep.agni",
            "fn down(n: Int) -> Int {\n    if n <= 0 {\n        return 0\n    }\n    return down(n - 1)\n}\n\nfn deep() -> Int\n    ensures result == 0\n{\n    return down(20000)\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "deep.agni", "--generated").ConfigureAwait(false);
        Check.Equal(0, generated.ExitCode, generated.Output + generated.Error);
        Check.Contains("NOT TESTED  deep: no generated input completed", generated.Output);
        Check.True(!generated.Output.Contains("BROKEN", StringComparison.Ordinal), generated.Output);
        Check.True(
            !generated.Output.Contains("'agni test' repeats it", StringComparison.Ordinal),
            "the output must not promise that 'agni test' repeats a failure that a compiled run does not have: " + generated.Output);
        Check.Contains("Some inputs were too deep for the test runner (limit: 10,000 nested calls).", generated.Output);
        string after = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "deep.agni"), cancellationToken).ConfigureAwait(false);
        Check.True(!after.Contains("generated failing input", StringComparison.Ordinal), "a test that passes under 'agni test' was saved: " + after);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "deep.agni").ConfigureAwait(false);
        Check.True(!again.Output.Contains("PASS", StringComparison.Ordinal), "no saved test pretends to repeat the failure: " + again.Output);
    }
}
