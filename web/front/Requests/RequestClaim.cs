namespace AgniWeb.Front;

internal enum ClaimState
{
    Unknown,
    Acquired,
    Pending,
    Completed,
    Uncertain
}

internal enum ClaimUse
{
    Refuse,
    Execute,
    Wait,
    ReturnSaved
}

internal static class RequestClaim
{
    internal static ClaimUse Decide(
        ClaimState state,
        string? currentContent,
        string? acceptedContent,
        bool allowed)
    {
        if (!allowed)
        {
            return ClaimUse.Refuse;
        }

        if (string.IsNullOrWhiteSpace(currentContent) || string.IsNullOrWhiteSpace(acceptedContent))
        {
            return ClaimUse.Refuse;
        }

        if (!string.Equals(currentContent, acceptedContent, StringComparison.Ordinal))
        {
            return ClaimUse.Refuse;
        }

        return state switch
        {
            ClaimState.Acquired => ClaimUse.Execute,
            ClaimState.Pending => ClaimUse.Wait,
            ClaimState.Completed => ClaimUse.ReturnSaved,
            _ => ClaimUse.Refuse
        };
    }
}
