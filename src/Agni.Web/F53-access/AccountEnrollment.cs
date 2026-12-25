using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed class AccountEnrollment
{
    internal AccountEnrollment(Guid accountId, string phoneSecret, ImmutableArray<string> recoveryCodes)
    {
        AccountId = accountId;
        PhoneSecret = phoneSecret;
        RecoveryCodes = recoveryCodes;
    }

    public Guid AccountId { get; }

    public string PhoneSecret { get; }

    public ImmutableArray<string> RecoveryCodes { get; }
}
