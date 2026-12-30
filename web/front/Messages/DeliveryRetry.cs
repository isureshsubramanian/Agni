namespace AgniWeb.Front;

internal enum DeliveryOutcome
{
    Unknown,
    Delivered,
    TemporaryFailure,
    PermanentFailure,
}

internal enum RetryDecision
{
    Unresolved,
    Delivered,
    Wait,
    Due,
    Exhausted,
    PermanentFailure,
}

internal static class DeliveryRetry
{
    internal static RetryDecision Decide(DeliveryOutcome outcome, int attempts, int limit, DateTimeOffset eligibleAt, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempts);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        return outcome switch
        {
            DeliveryOutcome.Delivered => RetryDecision.Delivered,
            DeliveryOutcome.PermanentFailure => RetryDecision.PermanentFailure,
            DeliveryOutcome.TemporaryFailure when attempts >= limit => RetryDecision.Exhausted,
            DeliveryOutcome.TemporaryFailure when now < eligibleAt => RetryDecision.Wait,
            DeliveryOutcome.TemporaryFailure => RetryDecision.Due,
            _ => RetryDecision.Unresolved,
        };
    }
}
