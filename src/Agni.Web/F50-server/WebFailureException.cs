namespace Agni.Web;

public sealed class WebFailureException : Exception
{
    public WebFailureException()
        : this(500, "unexpected", "Something went wrong")
    {
    }

    public WebFailureException(string message)
        : this(500, "unexpected", message)
    {
    }

    public WebFailureException(string message, Exception innerException)
        : this(500, "unexpected", message, innerException)
    {
    }

    public WebFailureException(int status, string kind, string shown, Exception? innerException = null)
        : base(kind, innerException)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(status, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(status, 599);
        Status = status;
        Kind = kind;
        Shown = shown;
    }

    public int Status { get; }

    public string Kind { get; }

    public string Shown { get; }

    public IReadOnlyList<InputProblem> Problems { get; init; } = [];

    public int RetryAfter { get; init; }

    public bool CloseConnection { get; init; }

    internal Access.SignInPuzzle? Puzzle { get; init; }
}
