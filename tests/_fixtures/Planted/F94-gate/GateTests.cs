using Agni.TestRunner;

namespace Agni.Fixtures.Planted;

internal static class GateTests
{
    [Test(FullGate = true)]
    private static async Task Gate_full_run_only(CancellationToken cancellationToken)
    {
        await Task.Yield();
    }

    [Test(Smoke = true, FullGate = true)]
    private static async Task Gate_smoke_and_full(CancellationToken cancellationToken)
    {
        await Task.Yield();
    }

    [Test]
    private static async Task Gate_skipped(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Skip("planted skip");
    }
}
