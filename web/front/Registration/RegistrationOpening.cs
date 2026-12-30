namespace AgniWeb.Front;

internal sealed class RegistrationDecision
{
    public RegistrationDecision(string websiteId, string decidedByPersonId, bool isOpen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(websiteId);
        ArgumentException.ThrowIfNullOrWhiteSpace(decidedByPersonId);

        WebsiteId = websiteId;
        DecidedByPersonId = decidedByPersonId;
        IsOpen = isOpen;
    }

    public string WebsiteId { get; }

    public string DecidedByPersonId { get; }

    public bool IsOpen { get; }
}

internal static class RegistrationOpening
{
    public static bool IsOpen(string websiteId, RegistrationDecision? verifiedDecision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(websiteId);

        return verifiedDecision is { IsOpen: true }
            && string.Equals(websiteId, verifiedDecision.WebsiteId, StringComparison.Ordinal);
    }
}
