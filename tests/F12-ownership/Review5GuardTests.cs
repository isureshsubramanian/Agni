using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class Review5GuardTests
{
    [Test(FullGate = true)]
    private static async Task A_variable_given_back_the_value_it_handed_over_is_still_allowed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn takei(owned n: Int) -> Int {\n    return n * 10\n}\n\nfn main() {\n    var x = 2\n    x = takei(owned x)\n    print(\"{x}\")\n}\n"));
    }

    [Test(FullGate = true)]
    private static async Task Frozen_on_a_parameter_that_can_change_still_counts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn f(owned n: Int) -> Int {\n    let b = frozen n\n    return b\n}\n\nfn main() {\n    print(\"{f(owned 1)}\")\n}\n"));
    }
}
