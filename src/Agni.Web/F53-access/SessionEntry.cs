namespace Agni.Web.Access;

internal sealed record SessionEntry(
    string Digest, long Person, Guid PersonId, DateTimeOffset Started, DateTimeOffset Used, PendingPhone? Pending)
{
    public override string ToString() => nameof(SessionEntry);
}
