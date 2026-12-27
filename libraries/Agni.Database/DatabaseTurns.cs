namespace Agni.Database;

internal sealed class DatabaseTurns
{
    private readonly Lock door = new();
    private readonly LinkedList<TaskCompletionSource> waiting = new();
    private bool taken;

    public async Task Enter(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        TaskCompletionSource mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (door)
        {
            if (!taken)
            {
                taken = true;
                return;
            }

            waiting.AddLast(mine);
        }

        await using CancellationTokenRegistration registration = stop.Register(() =>
        {
            lock (door)
            {
                if (waiting.Remove(mine))
                {
                    mine.SetCanceled(stop);
                }
            }
        });
        await mine.Task.ConfigureAwait(false);
    }

    public void Leave()
    {
        lock (door)
        {
            if (waiting.First is { } next)
            {
                waiting.RemoveFirst();
                next.Value.SetResult();
            }
            else
            {
                taken = false;
            }
        }
    }
}
