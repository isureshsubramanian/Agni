using Agni.TestRunner;

return await TestHost.RunFromMainAsync(
    args,
    typeof(Program).Assembly,
    FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)).ConfigureAwait(false);

internal static class TestRows
{
    public static async Task RunAsync(string label, Func<CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await check(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is CheckFailedException or InvalidOperationException)
        {
            throw new CheckFailedException(label + ": " + error.Message, error);
        }
    }
}
