using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed class AccessRecoveryCodes
{
    internal AccessRecoveryCodes(AccessStatus status, ImmutableArray<string> codes, TimeSpan retryAfter = default)
    {
        Status = status;
        Codes = codes;
        RetryAfter = retryAfter;
    }

    public AccessStatus Status { get; }

    public ImmutableArray<string> Codes { get; }

    public TimeSpan RetryAfter { get; }
}
