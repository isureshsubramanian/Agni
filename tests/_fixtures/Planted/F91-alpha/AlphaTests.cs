using Agni.TestRunner;

namespace Agni.Fixtures.Planted;

internal static class AlphaTests
{
    [Test(Smoke = true)]
    private static async Task Alpha_smoke_passes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(4, 2 + 2);
    }

    [Test]
    private static async Task Alpha_other_passes(CancellationToken cancellationToken)
    {
        await Task.Delay(1, cancellationToken).ConfigureAwait(false);
    }
}
