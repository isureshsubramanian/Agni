namespace Agni.Runtime;

public sealed class AgniStopException : Exception
{
    public AgniStopException()
        : this(string.Empty)
    {
    }

    public AgniStopException(string message)
        : base(message)
    {
    }

    public AgniStopException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal AgniStopException(StopKind kind, SourceLocation location, string message)
        : base(message)
    {
        Kind = kind;
        Location = location;
    }

    public StopKind Kind { get; }

    public SourceLocation Location { get; }
}
