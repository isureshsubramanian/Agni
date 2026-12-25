using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed class AccountEnrollment
{
    internal AccountEnrollment(Guid accountId, long personNumber, string phoneSecret, ImmutableArray<string> recoveryCodes)
    {
        AccountId = accountId;
        PersonNumber = personNumber;
        PhoneSecret = phoneSecret;
        RecoveryCodes = recoveryCodes;
    }

    public Guid AccountId { get; }

    public long PersonNumber { get; }

    public string PhoneSecret { get; }

    public ImmutableArray<string> RecoveryCodes { get; }
}
