using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class FunctionRows
{
    public static void Run<T>(
        IEnumerable<T> rows, Func<T, string> label, Action<T> verify, CancellationToken cancellationToken)
    {
        foreach (T row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                verify(row);
            }
            catch (Exception failure) when (failure is not OperationCanceledException and not TestSkippedException)
            {
                string detail = failure is CheckFailedException ? failure.Message : failure.ToString();
                throw new CheckFailedException($"{label(row)}: {detail}", failure);
            }
        }
    }

    public static async Task RunTogetherAsync<T>(
        IEnumerable<T> rows, Func<T, string> label, Func<T, CancellationToken, Task> verifyAsync, CancellationToken cancellationToken)
    {
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
        await System.Threading.Tasks.Parallel.ForEachAsync(rows, options, async (row, token) =>
        {
            try
            {
                await RunAsync([row], label, verifyAsync, token).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                failures.Enqueue(failure.Message);
            }
        }).ConfigureAwait(false);
        Check.True(failures.IsEmpty, string.Join("\n", failures));
    }

    public static async Task RunAsync<T>(
        IEnumerable<T> rows, Func<T, string> label, Func<T, CancellationToken, Task> verifyAsync, CancellationToken cancellationToken)
    {
        foreach (T row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await verifyAsync(row, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OperationCanceledException and not TestSkippedException)
            {
                string detail = failure is CheckFailedException ? failure.Message : failure.ToString();
                throw new CheckFailedException($"{label(row)}: {detail}", failure);
            }
        }
    }
}
