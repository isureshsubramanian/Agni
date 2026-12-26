namespace Agni.Web.Access;

public sealed class AccessResult
{
    internal AccessResult(AccessStatus status, string? value = null, TimeSpan retryAfter = default)
    {
        Status = status;
        Value = value;
        RetryAfter = retryAfter;
    }

    public AccessStatus Status { get; }

    public string? Value { get; }

    public TimeSpan RetryAfter { get; }

    internal SignInPuzzle? Puzzle { get; init; }

    internal string? KnownBrowser { get; init; }
}
