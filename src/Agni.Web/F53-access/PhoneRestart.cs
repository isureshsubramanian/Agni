namespace Agni.Web.Access;

public sealed class PhoneRestart
{
    internal PhoneRestart(PeopleChange change, string? account = null, string? code = null, TimeSpan retryAfter = default)
    {
        Change = change;
        Account = account;
        Code = code;
        RetryAfter = retryAfter;
    }

    public PeopleChange Change { get; }

    public string? Account { get; }

    public string? Code { get; }

    public TimeSpan RetryAfter { get; }

    public override string ToString() => nameof(PhoneRestart);
}
