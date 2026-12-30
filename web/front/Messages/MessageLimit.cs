namespace AgniWeb.Front;

internal sealed class MessageLimit
{
    private readonly Lock _gate = new();
    private readonly Queue<long> _accepted = new();
    private readonly int _maximum;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private long _latest = long.MinValue;

    internal MessageLimit(int maximum, TimeSpan window, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _maximum = maximum;
        _window = window;
        _timeProvider = timeProvider;
    }

    internal bool TryAcquire()
    {
        lock (_gate)
        {
            return TryAcquireCore(_timeProvider.GetTimestamp());
        }
    }

    private bool TryAcquireCore(long timestamp)
    {
        _latest = Math.Max(_latest, timestamp);

        while (_accepted.TryPeek(out var oldest)
            && _timeProvider.GetElapsedTime(oldest, _latest) >= _window)
        {
            _accepted.Dequeue();
        }

        if (_accepted.Count >= _maximum)
        {
            return false;
        }

        _accepted.Enqueue(_latest);
        return true;
    }
}
