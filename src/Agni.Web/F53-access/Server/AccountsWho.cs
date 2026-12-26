using Agni.Runtime;

namespace Agni.Web.Access;

internal sealed class AccountsWho(AccessLogin login, WebAccountsText accounts) : IWhoIsAsking
{
    public async ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken)
    {
        if (await login.IdentifyAsync([AccessCookies.SessionName + "=" + sessionNumber], cancellationToken).ConfigureAwait(false) is not { } person)
        {
            return null;
        }

        string[] roles = [.. person.Roles.Where(role => accounts.Roles.Contains(role, StringComparer.Ordinal))];
        return new PersonSession(person.Session.AccountId.ToString("N"), roles, person.Started, person.Started, Device: false)
        {
            Number = person.Session.PersonNumber,
            Email = person.Account,
            Ended = person.Session.Revoked,
            Login = person.Session,
        };
    }

    public ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<ProgramKey?>(null);
}
