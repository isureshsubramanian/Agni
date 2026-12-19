using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class Review9FoundTests
{
    [Test(FullGate = true)]
    private static async Task Unbounded_shift_in_rule_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Small = Int where value << value == 0\nfn main() {\n    print(\"{Small.from(64)}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
    }

    [Test(FullGate = true)]
    private static async Task Remainder_by_negative_one_is_safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Small = Int where value % -1 == 0\nfn main() {\n    print(\"{Small.from(1)}\")\n}\n");
    }
}
