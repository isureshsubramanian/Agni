using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class Review12FoundTests
{
    [Test(FullGate = true)]
    private static Task Await_placement_diagnostics_and_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("chained unwrap", A_chained_unwrap_after_await_reports_one_placement_error),
                ("misplaced await fix", Review12NearbyTests.The_misplaced_await_fix_waits_for_the_call_first),
                ("stray mut", Review5FoundTests.A_stray_mut_after_await_gives_one_error_and_no_wrong_await_fix),
            ], cancellationToken);

    private static Task A_chained_unwrap_after_await_reports_one_placement_error(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "async fn fetch() -> Int? {\n    return Some(1)\n}\n\n"
            + "async fn main() {\n    let x = await fetch().unwrap()\n}\n";
        CheckedFile file = CheckText(Source);
        Diagnostic[] diagnostics = [.. file.AllDiagnostics];
        Check.Equal(1, diagnostics.Length, "one misplaced await must give one error:\n" + DiagnosticText.Format(diagnostics));
        Check.True(diagnostics[0].Code.StartsWith("AGNI", StringComparison.Ordinal), "the error has an AGNI code");
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task Async_member_calls_report_the_applicable_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("async mut member", An_async_mut_member_does_not_cascade_to_its_caller),
                ("missing await on a nested call", Review12NearbyTests.An_async_call_inside_an_awaited_async_call_still_needs_its_own_await),
                ("async member without mut", Review12NearbyTests.An_async_member_without_mut_still_needs_await_at_its_caller),
            ], cancellationToken);

    private static Task An_async_mut_member_does_not_cascade_to_its_caller(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    async mut fn bump() {\n        n += 1\n    }\n}\n\n"
            + "fn main() {\n    var b = Box(n: 1)\n    mut b.bump()\n}\n";
        RejectedWith(Source, DiagnosticCodes.AsyncCannotChange);
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task Unsupported_mut_returns_keep_only_relevant_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("no missing-return error", An_unsupported_mut_return_type_does_not_require_a_return),
                ("unrelated errors remain", Review12NearbyTests.An_unsupported_mut_return_type_keeps_unrelated_body_errors),
            ], cancellationToken);

    private static Task An_unsupported_mut_return_type_does_not_require_a_return(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    mut fn bump() -> Int {\n        n += 1\n    }\n}\n";
        RejectedWith(Source, DiagnosticCodes.NotYetSupported);
        return Task.CompletedTask;
    }
}
