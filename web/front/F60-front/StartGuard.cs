using System.Diagnostics;

namespace AgniWeb.Front;

internal sealed class StartGuard
{
    public const int MostBadStarts = 5;
    private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(3);

    private readonly Lock gate = new();
    private readonly Queue<long> badStarts = new();
    private readonly TaskCompletionSource gaveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task GaveUp => gaveUp.Task;

    public void CountBadStart()
    {
        lock (gate)
        {
            badStarts.Enqueue(Stopwatch.GetTimestamp());
            while (Stopwatch.GetElapsedTime(badStarts.Peek()) > Remembered)
            {
                badStarts.Dequeue();
            }

            if (badStarts.Count >= MostBadStarts)
            {
                gaveUp.TrySetResult();
            }
        }
    }

    public void GiveUp() => gaveUp.TrySetResult();

    public void CountAnswer()
    {
        lock (gate)
        {
            badStarts.Clear();
        }
    }
}
