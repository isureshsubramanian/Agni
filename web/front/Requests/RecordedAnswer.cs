namespace AgniWeb.Front;

internal sealed class RecordedAnswer
{
    private readonly RequestIdentity _identity;
    private readonly string _contentId;
    private readonly byte[] _response;

    public RecordedAnswer(RequestIdentity identity, string contentId, byte[] response, int maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentId);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(response.Length, maximumBytes, nameof(response));
        _identity = identity;
        _contentId = contentId;
        _response = response.AsSpan().ToArray();
    }

    internal byte[]? CopyIfMatch(RequestIdentity identity, string contentId, ClaimState state, bool authorized, int maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentId);
        return _identity == identity && _response.Length <= maximumBytes
            && RequestClaim.Decide(state, contentId, _contentId, authorized) == ClaimUse.ReturnSaved
            ? _response.AsSpan().ToArray()
            : null;
    }
}
