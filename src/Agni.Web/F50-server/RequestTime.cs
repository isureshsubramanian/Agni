namespace Agni.Web;

internal sealed class RequestTime : IDisposable
{
    private readonly CancellationToken _visitorLeft;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _source;
    private ITimer? _timer;
    private CancellationTokenRegistration _ended;
    private volatile bool _isOver;
    private volatile bool _revoked;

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

    public bool Revoked => _revoked;

    public void EndWith(CancellationToken session) =>
        _ended = session.Register(static self => ((RequestTime)self!).Revoke(), this);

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
        _ended.Dispose();
        _source.Dispose();
    }

    private void Revoke()
    {
        _revoked = true;
        try
        {
            _source.Cancel();
        }
        catch (Exception problem) when (problem is ObjectDisposedException or AggregateException)
        {
        }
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
