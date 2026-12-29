namespace AgniWeb.Front;

internal readonly record struct ActionConfirmation(long PersonId, long ActionId, bool Confirmed, DateTimeOffset ConfirmedAt)
{
    public override string ToString() => nameof(ActionConfirmation);
}

internal readonly record struct DeviceEvidence(long PersonId, long ActionId, long DeviceId, bool Verified)
{
    public override string ToString() => nameof(DeviceEvidence);
}

internal readonly struct AccountAction(long personId, long actionId, bool personVerified)
{
    internal bool HasFreshConfirmation(ActionConfirmation proof, DateTimeOffset trustedNow, TimeSpan maximumAge) =>
        proof.Confirmed && Matches(proof.PersonId, proof.ActionId)
        && maximumAge > TimeSpan.Zero && proof.ConfirmedAt != default
        && proof.ConfirmedAt <= trustedNow && trustedNow - proof.ConfirmedAt <= maximumAge;

    internal bool HasTwoVerifiedDevices(DeviceEvidence first, DeviceEvidence second) =>
        first.DeviceId != second.DeviceId && VerifiedForThisAction(first) && VerifiedForThisAction(second);

    private bool VerifiedForThisAction(DeviceEvidence evidence) =>
        evidence.Verified && evidence.DeviceId > 0 && Matches(evidence.PersonId, evidence.ActionId);

    private bool Matches(long person, long action) =>
        personVerified && personId > 0 && actionId > 0 && person == personId && action == actionId;
}
