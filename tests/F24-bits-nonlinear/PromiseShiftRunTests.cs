using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Bits;

internal static class PromiseShiftRunTests
{
    [Test]
    private static async Task A_left_shift_in_a_promise_that_loses_bits_stops_compiled_and_interpreted(CancellationToken cancellationToken)
    {
        foreach ((string name, string source, string output, string stop) in (ValueTuple<string, string, string, string>[])
        [
            (
                "f24ensuresbits",
                "fn f(x: Int) -> Int\n    ensures result << 62 != 7\n{\n    return x\n}\n\nfn main() {\n    print(\"{f(1)} {1 << 63} {3 << 63}\")\n    print(\"{f(2)}\")\n}\n",
                "1 -9223372036854775808 -9223372036854775808\n",
                "Agni stopped the program: a '<<' in the promise of f lost bits at f24ensuresbits.agni:2:20"
            ),
            (
                "f24requiresbits",
                "fn g(x: Int, n: Int) -> Int\n    requires (x << n) >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(5, 0)}\")\n    print(\"{g(1, 63)}\")\n}\n",
                "5\n",
                "Agni stopped the program: a '<<' in the promise of g lost bits at f24requiresbits.agni:2:17"
            ),
        ])
        {
            await BehaviourKit.SameAsInterpreterAsync(name, source, output, 70, stop, cancellationToken).ConfigureAwait(false);
        }
    }
}
