namespace AgniWeb.Front;

internal sealed class WaitingLine(int mostWaiting)
{
    private readonly Lock gate = new();
    private readonly LinkedList<Copy> free = new();
    private readonly LinkedList<TaskCompletionSource<Copy>> waiting = new();

    public int Free
    {
        get
        {
            lock (gate)
            {
                return free.Count;
            }
        }
    }

    public int Waiting
    {
        get
        {
            lock (gate)
            {
                return waiting.Count;
            }
        }
    }

    public int MostWaiting => mostWaiting;

    public void Give(Copy copy)
    {
        lock (gate)
        {
            if (copy.IsEnded)
            {
                return;
            }

            while (waiting.First is { } next)
            {
                waiting.RemoveFirst();
                if (next.Value.TrySetResult(copy))
                {
                    return;
                }
            }

            free.AddLast(copy);
        }
    }

    public void Remove(Copy copy)
    {
        lock (gate)
        {
            free.Remove(copy);
        }
    }

    public async Task<Copy> TakeAsync(bool atTheFront, TimeSpan longest, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Copy> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (free.First is { } first)
            {
                free.RemoveFirst();
                return first.Value;
            }

            Join(mine, atTheFront);
        }

        try
        {
            return await mine.Task.WaitAsync(longest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is TimeoutException or OperationCanceledException)
        {
            await LeaveAsync(mine).ConfigureAwait(false);
            if (problem is TimeoutException)
            {
                throw new BusyException("no copy was free in time");
            }

            throw;
        }
    }

    private void Join(TaskCompletionSource<Copy> mine, bool atTheFront)
    {
        if (atTheFront)
        {
            waiting.AddFirst(mine);
            return;
        }

        if (waiting.Count >= mostWaiting)
        {
            throw new BusyException("too many requests wait for a copy");
        }

        waiting.AddLast(mine);
    }

    private async Task LeaveAsync(TaskCompletionSource<Copy> mine)
    {
        lock (gate)
        {
            waiting.Remove(mine);
        }

        if (!mine.TrySetCanceled(CancellationToken.None))
        {
            Give(await mine.Task.ConfigureAwait(false));
        }
    }
}
