using Agni.TestRunner;

namespace Agni.Fixtures.Planted;

internal static class BetaTests
{
    [Test]
    private static async Task Beta_passes(CancellationToken cancellationToken)
    {
        await Task.Yield();
    }

    [Test]
    private static async Task Beta_planted_failure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(5, 2 + 2, "planted");
    }

    [Test]
    private static void Beta_wrong_shape()
    {
    }
}
