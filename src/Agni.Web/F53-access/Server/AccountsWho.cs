using System.Net;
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

    public async ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken) =>
        await login.FindKeyAsync(key, cancellationToken).ConfigureAwait(false) is { } found
            ? new ProgramKey(AccountRefusals.Number(found.Person), found.Rights, found.Expires) { Number = found.Number, OwnerNumber = found.Person }
            : null;

    public ValueTask<TimeSpan> CountWrongKeyAsync(IPAddress visitor, CancellationToken cancellationToken) => login.CountWrongKeyAsync(visitor, cancellationToken);
}
