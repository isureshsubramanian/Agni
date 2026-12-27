using Agni.TestRunner;
using Agni.Tests.Cache;

if (args is ["--cache-writer", string folder, string writer])
{
    using var timeout = new CancellationTokenSource(RunnerOptions.DefaultTimeout);
    await CacheTests.RunWriterAsync(folder, writer, timeout.Token).ConfigureAwait(false);
    return 0;
}

if (args is [Agni.Tests.Functions.CodeGenKit.SampleLibraryOption, string program])
{
    Agni.Runtime.LibraryHandle.TrustForTests("Agni.Drafts");
    object? result = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(program).EntryPoint!.Invoke(null, null);
    return result is int code ? code : Environment.ExitCode;
}

Agni.Semantics.TextLibraries.TrustForTests("Agni.Drafts");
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
