using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class Review10FoundTests
{
    [Test(FullGate = true)]
    private static Task Moved_function_values_cannot_be_called(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("local function value", Calling_a_moved_function_value_is_refused),
                ("function parameter", Moved_function_parameter_cannot_be_called),
            ], cancellationToken);

    private static async Task Calling_a_moved_function_value_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        RejectedWith(
            "fn consume(owned f: fn(Int) -> Int) {\n    print(\"{f(1)}\")\n}\n\nfn main() {\n    let f = fn(n: Int) -> Int { n + 1 }\n    consume(owned f)\n    print(\"{f(2)}\")\n}\n",
            DiagnosticCodes.UsedAfterHandedOver);
    }

    [Test(FullGate = true)]
    private static Task Freezing_during_argument_evaluation_prevents_pending_mutation(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("later argument", Freezing_a_later_argument_prevents_the_pending_mutation),
                ("receiver", Frozen_receiver_cannot_be_changed_by_pending_call),
            ], cancellationToken);

    private static async Task Freezing_a_later_argument_prevents_the_pending_mutation(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        RejectedWith(
            "fn change(mut n: Int, k: Int) {\n    n += k\n}\n\nfn main() {\n    var n = 1\n    change(mut n, frozen n)\n    print(\"{n}\")\n}\n",
            DiagnosticCodes.ChangedAfterFrozen);
    }

    private static async Task Moved_function_parameter_cannot_be_called(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        RejectedWith("fn consume(owned f: fn(Int) -> Int) {}\nfn relay(owned f: fn(Int) -> Int) {\n    consume(owned f)\n    print(\"{f(3)}\")\n}\n", DiagnosticCodes.UsedAfterHandedOver);
    }

    private static async Task Frozen_receiver_cannot_be_changed_by_pending_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        RejectedWith("record Box {\n    n: Int\n    mut fn add(k: Int) {\n        n += k\n    }\n}\nfn main() {\n    var box = Box(n: 1)\n    mut box.add(frozen box.n)\n}\n", DiagnosticCodes.ChangedAfterFrozen);
    }

}
