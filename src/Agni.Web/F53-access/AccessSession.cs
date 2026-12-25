namespace Agni.Web.Access;

public sealed class AccessSession
{
    internal AccessSession(Guid accountId, long personNumber, string digest, CancellationToken revoked)
    {
        AccountId = accountId;
        PersonNumber = personNumber;
        Digest = digest;
        Revoked = revoked;
    }

    public Guid AccountId { get; }

    public long PersonNumber { get; }

    public CancellationToken Revoked { get; }

    internal string Digest { get; }
}
