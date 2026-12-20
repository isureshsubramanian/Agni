using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foreign;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class AsyncCheckTests
{
    [Test(Smoke = true)]
    private static async Task Samples_check_without_errors(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "async-sequence", "async-failures", "async-record", "async-dotnet", "async-file" })
        {
            await BindingKit.AcceptedAsync(await AsyncKit.SampleAsync(name, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(Smoke = true)]
    private static async Task Missing_await_diagnostics_offer_contextual_fixes(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("async caller", Forgetting_await_is_rejected_with_a_machine_safe_fix),
            ("plain caller", Forgetting_await_in_a_function_that_is_not_async_names_both_changes),
            ("forgotten await preserves the value type", A_forgotten_await_gives_one_error_and_the_value_keeps_its_type),
            ("waiting in a test", Waiting_inside_a_test_is_allowed_and_a_missing_await_there_has_a_safe_fix),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Forgetting_await_is_rejected_with_a_machine_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(AsyncKit.Load + "async fn main() {\n    let n = load()\n    print(\"{n + 1}\")\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.AwaitMissing);
        Check.Equal("load()", Underlined(error), "underlined");
        Check.Contains("'await load(...)'", error.Message);
        Check.True(error.Fixes.Single().IsMachineSafe, "inside an async function, writing 'await' is all it takes");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    private static async Task Forgetting_await_in_a_function_that_is_not_async_names_both_changes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(AsyncKit.Load + "fn total() -> Int {\n    return load() + 1\n}\n\nfn main() {\n    print(\"{total()}\")\n}\n", DiagnosticCodes.AwaitMissing);
        Check.Equal("load()", Underlined(error), "underlined");
        Check.Contains("'total' must become 'async fn total'", error.Message);
        SuggestedFix fix = error.Fixes.Single();
        Check.True(!fix.IsMachineSafe, "making a function async changes its callers too, so a person decides");
        Check.Equal(2, fix.Edits.Count, "the fix writes 'async' and 'await'");
        Check.Equal("async ", fix.Edits[0].Replacement);
        Check.Equal("await ", fix.Edits[1].Replacement);
    }

    [Test(Smoke = true)]
    private static Task Await_outside_async_offers_to_make_the_caller_async(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("one misplaced await", Await_in_a_function_that_is_not_async_is_rejected),
                ("two mistakes", Two_mistakes_in_one_function_offer_to_make_it_async_only_once),
            ], cancellationToken);

    private static async Task Await_in_a_function_that_is_not_async_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(AsyncKit.Load + "fn main() {\n    let n = await load()\n    print(\"{n}\")\n}\n", DiagnosticCodes.AwaitOutsideAsync);
        Check.Equal("await", Underlined(error), "underlined");
        Check.Contains("'main' is not 'async'", error.Message);
        Check.Equal("async ", error.Fixes.Single().Edits.Single().Replacement);
    }

    private static async Task Two_mistakes_in_one_function_offer_to_make_it_async_only_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(AsyncKit.Load + "fn main() {\n    let a = await load()\n    let b = load()\n    print(\"{a + b}\")\n}\n");
        Check.Equal("AGNI2701,AGNI2700", Codes(file), "both mistakes are reported");
        int asyncEdits = file.AllDiagnostics.SelectMany(d => d.Fixes).SelectMany(f => f.Edits).Count(e => e.Replacement == "async ");
        Check.Equal(1, asyncEdits, "only one fix writes 'async'");
    }

    [Test]
    private static Task Awaiting_a_non_waiting_value_is_refused(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("synchronous call and fix", Await_on_a_call_that_does_not_wait_is_rejected_with_a_machine_safe_fix),
                ("plain value", Await_on_a_plain_value_is_rejected),
            ], cancellationToken);

    private static async Task Await_on_a_call_that_does_not_wait_is_rejected_with_a_machine_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\n\nasync fn main() {\n    print(\"{await double(2)}\")\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.NothingToAwait);
        Check.Contains("'double' is not 'async'", error.Message);
        Check.True(error.Fixes.Single().IsMachineSafe, "removing 'await' keeps the meaning");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    private static async Task Await_on_a_plain_value_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("async fn main() {\n    let n = await 5\n    print(\"{n}\")\n}\n", DiagnosticCodes.NothingToAwait);
        Check.Equal("await", Underlined(error), "underlined");
    }

    private static async Task A_forgotten_await_gives_one_error_and_the_value_keeps_its_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(AsyncKit.Load + "async fn main() {\n    let n = load()\n    let m: Text = n\n}\n");
        Check.Equal("AGNI2700,AGNI2005", Codes(file), "the missing await and the separate type mistake, nothing else");
    }

    [Test]
    private static Task Awaited_results_follow_normal_result_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unused result", A_waited_result_that_is_not_used_is_rejected_like_any_other),
                ("function gives nothing", Using_the_result_of_an_async_function_that_gives_nothing_names_it),
            ], cancellationToken);

    private static async Task A_waited_result_that_is_not_used_is_rejected_like_any_other(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(AsyncKit.Load + "async fn main() {\n    await load()\n}\n", DiagnosticCodes.UnusedResult);
        Check.Contains("'load'", error.Message);
        Only(CheckText(AsyncKit.Save + "async fn main() {\n    await save(true)\n}\n"), DiagnosticCodes.ResultIgnored);
    }

    private static async Task Using_the_result_of_an_async_function_that_gives_nothing_names_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("async fn ping() {\n    print(\"p\")\n}\n\nasync fn main() {\n    let x = await ping()\n}\n", DiagnosticCodes.NoValueToUse);
        Check.Contains("'ping' gives nothing back", error.Message);
    }

    private static async Task Waiting_inside_a_test_is_allowed_and_a_missing_await_there_has_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(AsyncKit.Load + "test \"loads\" {\n    assert await load() == 5\n}\n"));
        CheckedFile file = CheckText(AsyncKit.Load + "test \"loads\" {\n    assert load() == 5\n}\n");
        Diagnostic call = Only(file, DiagnosticCodes.AwaitMissing);
        Check.Equal("load()", Underlined(call), "underlined");
        Check.True(call.Fixes.Single().IsMachineSafe, "a test may wait, so writing 'await' is all it takes");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task An_async_main_may_give_back_an_exit_code(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(AsyncKit.Load + "async fn main() -> Int {\n    return await load()\n}\n"));
        Diagnostic error = RejectedWith("async fn main() -> Text {\n    return \"no\"\n}\n", DiagnosticCodes.MainShape);
        Check.Contains("exit code", error.Message);
    }

    [Test]
    private static async Task Changing_parameters_on_an_async_function_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic parameter = RejectedWith("async fn bump(mut n: Int) {\n    n += 1\n}\n\nasync fn main() {\n    var x = 1\n    await bump(mut x)\n}\n", DiagnosticCodes.AsyncCannotChange);
        Check.Equal("mut", Underlined(parameter), "underlined");
        Check.True(!parameter.Message.Contains("not yet", StringComparison.Ordinal), "a decided refusal (D-233), not a later feature");
        Diagnostic member = RejectedWith(
            "record Counter {\n    n: Int\n\n    async mut fn bump() {\n        n += 1\n    }\n}\n\nfn main() {\n}\n",
            DiagnosticCodes.AsyncCannotChange);
        Check.Equal("async", Underlined(member), "underlined");
    }

    [Test(Smoke = true)]
    private static async Task Async_dotnet_binding_diagnostics_match_the_signature_and_call(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("missing async", A_binding_without_async_to_a_dotnet_method_that_finishes_later_is_rejected),
            ("unnecessary async", An_async_binding_to_a_dotnet_method_that_answers_at_once_is_rejected),
            ("missing await", Calling_an_async_binding_without_await_is_rejected),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_binding_without_async_to_a_dotnet_method_that_finishes_later_is_rejected(CancellationToken cancellationToken)
    {
        Diagnostic error = await BindingKit.RejectedWithAsync(
            "foreign \"System.Threading.Tasks.Task\" {\n    fn Delay(milliseconds: Int)\n}\n\nfn main() {\n}\n",
            DiagnosticCodes.ForeignAsyncMismatch,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("'async fn Delay'", error.Message);
        Check.Equal("async ", error.Fixes.Single().Edits.Single().Replacement);
    }

    private static async Task An_async_binding_to_a_dotnet_method_that_answers_at_once_is_rejected(CancellationToken cancellationToken)
    {
        Diagnostic error = await BindingKit.RejectedWithAsync(
            "foreign \"System.Math\" {\n    async fn Abs(n: Int) -> Int\n}\n\nfn main() {\n}\n",
            DiagnosticCodes.ForeignAsyncMismatch,
            cancellationToken).ConfigureAwait(false);
        Check.Equal("async", Underlined(error), "underlined");
        Check.Contains("without 'async'", error.Message);
    }

    private static async Task Calling_an_async_binding_without_await_is_rejected(CancellationToken cancellationToken)
    {
        Diagnostic error = await BindingKit.RejectedWithAsync(
            AsyncKit.Delay + "async fn main() {\n    let done = Delay(5)\n    print(\"{done}\")\n}\n",
            DiagnosticCodes.AwaitMissing,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("an 'async' binding to .NET", error.Message);
    }
}
