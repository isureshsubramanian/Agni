namespace AgniWeb.Front;

internal sealed record AccountNotice
{
    private AccountNotice(string accountId, string eventId, DateTimeOffset changedAt)
    {
        AccountId = accountId;
        EventId = eventId;
        ChangedAt = changedAt;
    }

    internal string AccountId { get; }

    internal string EventId { get; }

    internal DateTimeOffset ChangedAt { get; }

    internal static AccountNotice CreateForConfirmedChange(
        string accountId,
        string eventId,
        DateTimeOffset changedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);

        if (changedAt == default)
        {
            throw new ArgumentException("A change time is required.", nameof(changedAt));
        }

        return new AccountNotice(accountId, eventId, changedAt);
    }
}
