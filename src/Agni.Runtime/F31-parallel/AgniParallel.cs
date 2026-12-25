namespace Agni.Runtime;

public static class AgniParallel
{
    public static Task<T> Start<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ContainedWork.Current?.Start(() => Task.FromResult(work())) ?? Task.Run(work);
    }

    public static Task Start(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ContainedWork.Current?.Start(() =>
        {
            work();
            return Task.CompletedTask;
        }) ?? Task.Run(work);
    }

    public static Task<T> StartAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ContainedWork.Current?.Start(Item) ?? Task.Run(Item);

        Task<T> Item()
        {
            OpenTransactions.EnterParallelItem();
            return work();
        }
    }

    public static Task StartAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ContainedWork.Current?.Start(Item) ?? Task.Run(Item);

        Task Item()
        {
            OpenTransactions.EnterParallelItem();
            return work();
        }
    }
}
