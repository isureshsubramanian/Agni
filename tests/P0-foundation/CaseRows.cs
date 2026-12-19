using Agni.TestRunner;

namespace Agni.Tests;

internal static class CaseRows
{
    internal static async Task RunAsync(
        (string Label, Func<CancellationToken, Task> Check)[] rows,
        CancellationToken cancellationToken)
    {
        foreach ((string label, Func<CancellationToken, Task> check) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await check(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{label}: {exception.Message}", exception);
            }
        }
    }
}
