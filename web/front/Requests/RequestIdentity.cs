namespace AgniWeb.Front;

internal sealed record RequestIdentity
{
    public RequestIdentity(string verifiedPersonId, string requestNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedPersonId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestNumber);

        VerifiedPersonId = verifiedPersonId;
        RequestNumber = requestNumber;
    }

    public string VerifiedPersonId { get; }

    public string RequestNumber { get; }

    public override string ToString() => "[redacted]";
}
