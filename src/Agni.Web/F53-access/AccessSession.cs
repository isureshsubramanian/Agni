namespace Agni.Web.Access;

public sealed class AccessSession
{
    internal AccessSession(Guid accountId, string digest, CancellationToken revoked)
    {
        AccountId = accountId;
        Digest = digest;
        Revoked = revoked;
    }

    public Guid AccountId { get; }

    public CancellationToken Revoked { get; }

    internal string Digest { get; }
}
