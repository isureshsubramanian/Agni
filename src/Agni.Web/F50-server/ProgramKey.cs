namespace Agni.Web;

public sealed class ProgramKey(string owner, IReadOnlyList<string> rights, DateTimeOffset ends)
{
    private volatile bool _cancelled;

    public string Owner { get; } = owner;

    public IReadOnlyList<string> Rights { get; } = rights;

    public DateTimeOffset Ends { get; } = ends;

    public bool Cancelled
    {
        get => _cancelled;
        set => _cancelled = value;
    }
}
