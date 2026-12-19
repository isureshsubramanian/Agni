using System.Diagnostics;
using System.Reflection;

namespace Agni.TestRunner;

public static class TestExecutor
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    public static async Task<TestResult> RunAsync(TestCase test, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);
        var watch = Stopwatch.StartNew();
        TestResult Result(TestOutcome outcome, string? message) =>
            new(test.Group, test.Name, outcome, watch.Elapsed, message);

        if (test.Problem is not null)
        {
            return Result(TestOutcome.Failed, test.Problem);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            object? returned = test.Method.Invoke(
                null, BindingFlags.DoNotWrapExceptions, binder: null, [limit.Token], culture: null);
            if (returned is not Task task)
            {
                return Result(TestOutcome.Failed, "The test returned no task.");
            }

            await task.WaitAsync(timeout + Grace, cancellationToken).ConfigureAwait(false);
            return Result(TestOutcome.Passed, null);
        }
        catch (TimeoutException)
        {
            return Result(TestOutcome.Failed, TimeLimitMessage(timeout) + " It also ignored the request to stop.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(TestOutcome.Cancelled, "The run was cancelled.");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            return Result(TestOutcome.Failed, TimeLimitMessage(timeout));
        }
        catch (TestSkippedException skipped)
        {
            return Result(TestOutcome.Skipped, skipped.Message);
        }
        catch (CheckFailedException failure)
        {
            return Result(TestOutcome.Failed, failure.Message);
        }
        catch (Exception unexpected)
        {
            return Result(TestOutcome.Failed, unexpected.ToString());
        }
    }

    private static string TimeLimitMessage(TimeSpan timeout) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"The test went over its time limit of {timeout.TotalSeconds:0} seconds.");
}
