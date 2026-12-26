namespace Agni.Web;

public sealed record PersonSession(string User, IReadOnlyList<string> Roles, DateTimeOffset Made, DateTimeOffset Proof, bool Device)
{
    public long? Number { get; init; }

    public string? Email { get; init; }

    public CancellationToken Ended { get; init; }

    internal Access.AccessSession? Login { get; init; }
}
