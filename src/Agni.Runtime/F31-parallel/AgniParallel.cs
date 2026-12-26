namespace Agni.Runtime;

public static class AgniParallel
{
    public static Task<T> Start<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(work);
    }

    public static Task Start(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(work);
    }

    public static Task<T> StartAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(work);
    }

    public static Task StartAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(work);
    }
}
