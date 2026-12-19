using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class Review12NearbyTests
{
    private const string Fetch = "async fn fetch() -> Int? {\n    return Some(1)\n}\n\n";

    [Test(FullGate = true)]
    private static Task The_misplaced_await_fix_waits_for_the_call_first(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckedFile file = CheckText(Fetch + "async fn main() {\n    let x = await fetch().unwrap()\n}\n");
        Only(file, DiagnosticCodes.NothingToAwait);
        string fixedText = ApplySafeFixes(file);
        Check.True(fixedText.Contains("(await fetch()).unwrap()", StringComparison.Ordinal), "the fix adds brackets: " + fixedText);
        Accepted(CheckText(fixedText));
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task An_async_call_inside_an_awaited_async_call_still_needs_its_own_await(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    async fn read() -> Int {\n        return n\n    }\n}\n\n"
            + "async fn load() -> Box {\n    return Box(n: 1)\n}\n\n"
            + "async fn main() {\n    let x = await load().read()\n}\n";
        RejectedWith(Source, DiagnosticCodes.AwaitMissing);
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task An_async_member_without_mut_still_needs_await_at_its_caller(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    async fn read() -> Int {\n        return n\n    }\n}\n\n"
            + "async fn main() {\n    let b = Box(n: 1)\n    let x = b.read()\n}\n";
        RejectedWith(Source, DiagnosticCodes.AwaitMissing);
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task An_unsupported_mut_return_type_keeps_unrelated_body_errors(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    mut fn bump() -> Int {\n        n += zz\n    }\n}\n";
        string codes = Codes(CheckText(Source));
        Check.Equal(DiagnosticCodes.NotYetSupported.Code + "," + DiagnosticCodes.UnknownName.Code, codes, "header and body errors are independent");
        return Task.CompletedTask;
    }
}
