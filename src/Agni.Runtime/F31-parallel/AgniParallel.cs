using Agni.Observability;

namespace Agni.Runtime;

public static class AgniParallel
{
    public static Task<T> Start<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(Watching ? Measured(work) : work);
    }

    public static Task Start(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(Watching ? Measured(work) : work);
    }

    public static Task<T> StartAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(Watching ? MeasuredAsyncWork(work) : work);
    }

    public static Task StartAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(Watching ? MeasuredAsyncWork(work) : work);
    }

    private static bool Watching => Signals.BackgroundWork?.Enabled == true;

    private static Action Measured(Action work) => () =>
    {
        using var scope = Signals.BackgroundWork?.Begin();
        work();
        scope?.Finish();
    };

    private static Func<T> Measured<T>(Func<T> work) => () =>
    {
        using var scope = Signals.BackgroundWork?.Begin();
        T result = work();
        scope?.Finish();
        return result;
    };

    private static Func<Task> MeasuredAsyncWork(Func<Task> work) => () => Observe(work).Unwrap();

    private static Func<Task<T>> MeasuredAsyncWork<T>(Func<Task<T>> work) => () => Observe(work).Unwrap();

    private static Task<TTask> Observe<TTask>(Func<TTask> work) where TTask : Task
    {
        var scope = Signals.BackgroundWork?.Begin();
        try
        {
            TTask task = work();
            return task.ContinueWith((finished, _) =>
            {
                scope?.Finish(finished.IsCanceled ? OperationOutcome.Cancelled
                    : finished.IsFaulted ? OperationOutcome.Failed : OperationOutcome.Completed);
                scope?.Dispose();
                return task;
            }, null, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception error)
        {
            if (error is OperationCanceledException)
            {
                scope?.Finish(OperationOutcome.Cancelled);
            }

            scope?.Dispose();
            throw;
        }
    }
}
