using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;
using Agni.Tests.InLanguageTests;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class WaitingDecisionTests
{
    private const string WaitingTests = AsyncKit.Load
        + "test \"loads five\" {\n    let n = await load()\n    assert n == 5\n}\n\n"
        + "test \"loads six\" {\n    assert await load() == 6\n}\n";

    [Test(Smoke = true)]
    private static Task A_binding_waits_on_a_real_file_and_leaves_out_the_cancellation_token(CancellationToken cancellationToken) =>
        AsyncKit.SampleRunsAsync(
            "async-file",
            "written\nread: tea 250\ncould not read: a .NET method failed in System.IO.File.ReadAllTextAsync (System.IO.FileNotFoundException)\n",
            cancellationToken);

    [Test]
    private static Task Cancellation_token_omission_follows_binding_signatures(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("required token", A_cancellation_token_that_must_be_given_cannot_be_left_out),
                ("omission marker and suggestion", A_binding_that_leaves_out_the_token_is_marked_and_the_suggestion_omits_it),
            ], cancellationToken);

    private static async Task A_cancellation_token_that_must_be_given_cannot_be_left_out(CancellationToken cancellationToken)
    {
        Diagnostic error = await BindingKit.RejectedWithAsync(
            "foreign \"System.Threading.Tasks.Task\" {\n    async fn FromCanceled() -> Result<Nothing, ForeignError>\n}\n\nfn main() {\n}\n",
            DiagnosticCodes.ForeignNoMatchingOverload,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("FromCanceled", error.Message);
    }

    private static async Task A_binding_that_leaves_out_the_token_is_marked_and_the_suggestion_omits_it(CancellationToken cancellationToken)
    {
        await BindingKit.AcceptedAsync(
            "foreign \"System.IO.File\" {\n    async fn ReadAllTextAsync(path: Text) -> Result<Text, ForeignError>\n}\n\nfn main() {\n}\n",
            cancellationToken).ConfigureAwait(false);
        Diagnostic error = await BindingKit.RejectedWithAsync(
            "foreign \"System.IO.File\" {\n    async fn ReadAllTextAsync(path: Int) -> Result<Text, ForeignError>\n}\n\nfn main() {\n}\n",
            DiagnosticCodes.ForeignNoMatchingOverload,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("'async fn ReadAllTextAsync(path: Text) -> Text'", error.Message);
    }

    [Test]
    private static async Task Async_main_exit_codes_are_checked_in_both_modes(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("valid exit code", An_async_main_gives_back_its_exit_code_the_same_both_ways),
            ("out of range", An_async_main_exit_code_out_of_range_stops_the_same_both_ways),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task An_async_main_gives_back_its_exit_code_the_same_both_ways(CancellationToken cancellationToken) =>
        BindingKit.SameEverywhereAsync(
            "f13asyncexit",
            AsyncKit.Load + "async fn main() -> Int {\n    let n = await load()\n    print(\"{n}\")\n    return n - 2\n}\n",
            "5\n",
            3,
            null,
            cancellationToken);

    private static Task An_async_main_exit_code_out_of_range_stops_the_same_both_ways(CancellationToken cancellationToken) =>
        AsyncKit.StopsAsync(
            "asyncexitrange",
            "async fn main() -> Int {\n    return 300\n}\n",
            string.Empty,
            "Agni stopped the program: exit code out of range in main returned 300 at f13asyncexitrange.agni:1:10",
            cancellationToken);

    [Test]
    private static async Task Waiting_tests_run_in_both_modes(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("interpreter", A_test_that_waits_runs_in_the_interpreter),
            ("compiled", A_test_that_waits_runs_when_compiled),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_test_that_waits_runs_in_the_interpreter(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(WaitingTests, "f13wait.agni");
        Check.True(program.FindTest("loads five")!.IsAsync, "a test with 'await' waits");
        using var output = new StringWriter();
        CoreRunResult five = await CoreInterpreter.RunTestAsync(program, "loads five", output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, five.Outcome, "a passing waiting test: " + five.StopMessage);
        CoreRunResult six = await CoreInterpreter.RunTestAsync(program, "loads six", output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal("Agni stopped the program: assert failed in await load() == 6 at f13wait.agni:11:5\n", six.StopMessage, "a failing waiting test");
    }

    private static async Task A_test_that_waits_runs_when_compiled(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("f13-wait");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "waits.agni"), WaitingTests, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "waits.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "one test fails: " + result.Error);
        Check.Contains("PASS  loads five", result.Output);
        Check.Contains("FAIL  loads six", result.Output);
        Check.Contains("assert failed in await load() == 6 at waits.agni:11:5", result.Output);
    }

    [Test]
    private static async Task A_misplaced_prefix_word_gives_one_error_and_no_wrong_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Head = "record C {\n    n: Int\n\n    mut fn bump() {\n        n += 1\n    }\n}\n\nfn h() -> Int {\n    return 2\n}\n\nasync fn a() -> Int {\n    return 1\n}\n\nasync fn main() {\n    var c = C(n: 1)\n    ";
        foreach (string line in new[] { "let x = h() await", "let x = a() await", "mut await c.bump()", "let y = frozen not true" })
        {
            CheckedFile file = CheckText(Head + line + "\n    print(\"{c}\")\n}\n");
            Check.True(file.AllDiagnostics.Count() == 1, line + ": D-193, one mistake, one error; got:\n" + DiagnosticText.Format(file.AllDiagnostics));
            Check.True(!file.AllDiagnostics.Any(d => d.Fixes.Any(f => f.IsMachineSafe)), line + ": no machine-safe fix guesses what was meant");
        }
    }
}
