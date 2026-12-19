using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class Review12FoundTests
{
    [Test(FullGate = true)]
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
    private static Task An_async_mut_member_does_not_cascade_to_its_caller(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    async mut fn bump() {\n        n += 1\n    }\n}\n\n"
            + "fn main() {\n    var b = Box(n: 1)\n    mut b.bump()\n}\n";
        RejectedWith(Source, DiagnosticCodes.AsyncCannotChange);
        return Task.CompletedTask;
    }

    [Test(FullGate = true)]
    private static Task An_unsupported_mut_return_type_does_not_require_a_return(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Source = "record Box {\n    n: Int\n\n    mut fn bump() -> Int {\n        n += 1\n    }\n}\n";
        RejectedWith(Source, DiagnosticCodes.NotYetSupported);
        return Task.CompletedTask;
    }
}
