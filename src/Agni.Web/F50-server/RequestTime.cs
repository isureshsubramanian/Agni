namespace Agni.Web;

internal sealed class RequestTime : IDisposable
{
    private readonly CancellationToken _visitorLeft;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _source;
    private ITimer? _timer;
    private volatile bool _isOver;

    public RequestTime(TimeProvider clock, CancellationToken visitorLeft)
    {
        _visitorLeft = visitorLeft;
        _clock = clock;
        _source = CancellationTokenSource.CreateLinkedTokenSource(visitorLeft);
        Token = _source.Token;
    }

    public CancellationToken Token { get; }

    public bool IsOver => _isOver;

    public CancellationToken VisitorLeft => _visitorLeft;

    public void EndAfter(TimeSpan time)
    {
        if (_timer is null)
        {
            _timer = _clock.CreateTimer(static self => ((RequestTime)self!).End(), this, time, Timeout.InfiniteTimeSpan);
            return;
        }

        _timer.Change(time, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _source.Dispose();
    }

    private void End()
    {
        _isOver = !_visitorLeft.IsCancellationRequested;
        try
        {
            _source.Cancel();
        }
        catch (Exception problem) when (problem is ObjectDisposedException or AggregateException)
        {
        }
    }
}
