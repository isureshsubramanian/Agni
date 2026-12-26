using System.Globalization;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    public ValueTask<PhoneRestart> RestartPhoneAsync(AccessSession by, string manager, long number, bool personChecked, CancellationToken cancellationToken) =>
        RestartPhoneAsync(by.PersonNumber.ToString(CultureInfo.InvariantCulture), s_resetWindow, async (transaction, token) =>
        {
            if (await transaction.FindSessionAsync(by.Digest, forUpdate: false, token).ConfigureAwait(false) is null ||
                !await AccessMarks.HasAsync(transaction, by.PersonNumber, manager, token).ConfigureAwait(false))
            {
                return (PeopleChange.NotManager, null);
            }

            if (number == by.PersonNumber)
            {
                return (PeopleChange.OwnAccount, null);
            }

            if (await transaction.FindPersonAsync(number, forUpdate: true, token).ConfigureAwait(false) is not { } person ||
                await RolesOfMemberAsync(transaction, person, token).ConfigureAwait(false) is not { } roles)
            {
                return (PeopleChange.NoPerson, null);
            }

            return !personChecked && roles.Contains(AccessMarks.MailedPassword, StringComparer.Ordinal)
                ? (PeopleChange.PasswordByMail, null)
                : (PeopleChange.Done, person);
        }, cancellationToken);

    public ValueTask<PhoneRestart> RestartLastManagerPhoneAsync(string account, string manager, TimeSpan valid, CancellationToken cancellationToken) =>
        RestartPhoneAsync(AccessMarks.Server, valid, async (transaction, token) =>
        {
            if (AccountName(account) is not { } name ||
                await transaction.FindPersonAsync(name, forUpdate: true, token).ConfigureAwait(false) is not { } person ||
                await RolesOfMemberAsync(transaction, person, token).ConfigureAwait(false) is not { } roles ||
                !roles.Contains(manager, StringComparer.Ordinal))
            {
                return (PeopleChange.NoPerson, null);
            }

            IReadOnlyList<long> active = await ActiveHoldersAsync(transaction, manager, token).ConfigureAwait(false);
            return active.Any(holder => holder != person.Number) ? (PeopleChange.OtherManager, null) : (PeopleChange.Done, person);
        }, cancellationToken);

    private async ValueTask<PhoneRestart> RestartPhoneAsync(string by, TimeSpan valid,
        Func<IAccessTransaction, CancellationToken, ValueTask<(PeopleChange Change, AccessAccount? Person)>> choose, CancellationToken cancellationToken)
    {
        AccessChange? change = null;
        PhoneRestart result = await InStore(async (transaction, now, token) =>
        {
            change = null;
            await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
            (PeopleChange answer, AccessAccount? chosen) = await choose(transaction, token).ConfigureAwait(false);
            if (chosen is not { } person)
            {
                return new PhoneRestart(answer);
            }

            TimeSpan wait = await TakeTurnAsync(transaction, "phone-restart:" + AccessTokens.DigestText(person.Name), now, token).ConfigureAwait(false);
            if (wait > TimeSpan.Zero)
            {
                return new PhoneRestart(PeopleChange.SlowDown, retryAfter: wait);
            }

            var version = Guid.NewGuid();
            await transaction.RemoveSessionsAsync(person.Number, null, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with
            {
                SealedPhone = string.Empty,
                LastPhoneStep = -1,
                CredentialVersion = version,
                ChallengeVersion = Guid.NewGuid()
            }, token).ConfigureAwait(false);
            await transaction.ReplaceRecoveryCodesAsync(person.Number, [], token).ConfigureAwait(false);
            string mark = AccessMarks.PhoneRestartBy + by;
            await transaction.RemoveRoleAsync(person.Number, mark, token).ConfigureAwait(false);
            await transaction.AddRoleAsync(person.Number, mark, now, token).ConfigureAwait(false);
            string code = AccessTokens.Create();
            await transaction.AddResetCodeAsync(AccessTokens.Digest(code)!, new PasswordReset(person.Number, PhoneRestartVersion(version), now), now + valid, token)
                .ConfigureAwait(false);
            change = new AccessChange(person.Name, AccessChangeKind.PhoneRestarted, now);
            return new PhoneRestart(PeopleChange.Done, person.Name, code);
        }, cancellationToken).ConfigureAwait(false);
        if (change is not null)
        {
            Report(change);
        }

        return result;
    }

    private static async ValueTask<IReadOnlyList<string>?> RolesOfMemberAsync(IAccessTransaction transaction, AccessAccount person, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> roles = await transaction.ReadRolesAsync(person.Number, cancellationToken).ConfigureAwait(false);
        return person.PasswordHash == AccessMarks.Invited || roles.Contains(AccessMarks.Joining, StringComparer.Ordinal) ||
            roles.Contains(AccessMarks.Closed, StringComparer.Ordinal) ? null : roles;
    }
}
