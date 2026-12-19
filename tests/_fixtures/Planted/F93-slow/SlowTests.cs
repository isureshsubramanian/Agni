using Agni.TestRunner;

namespace Agni.Fixtures.Planted;

internal static class SlowTests
{
    [Test]
    private static async Task Slow_never_finishes(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
    }
}
