namespace Agni.Web.Tests.FilesCalls;

internal sealed class ManualCallTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
{
    private TimerCallback? active = callback;
    internal TimeSpan DueTime { get; } = dueTime;

    internal void Fire() => Volatile.Read(ref active)?.Invoke(state);

    public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

    public void Dispose() => Interlocked.Exchange(ref active, null);

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
