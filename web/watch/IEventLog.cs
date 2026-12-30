namespace AgniWatch;

public sealed record Happening(EventKind Kind)
{
    public string Request { get; init; } = "";
    public string Who { get; init; } = "";
    public string From { get; init; } = "";
    public string Address { get; init; } = "";
    public int Status { get; init; }
    public long Milliseconds { get; init; }
    public string Detail { get; init; } = "";
}

public interface IEventLog : IAsyncDisposable
{
    bool CanWrite { get; }

    void Write(Happening happening);

    bool CheckNow() => CanWrite;
}
