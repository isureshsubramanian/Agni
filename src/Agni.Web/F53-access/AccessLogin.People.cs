using Agni.Runtime;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private const int InvitationsPerWindow = 3;

    public ValueTask<Invitation?> InviteAsync(string account, IReadOnlyCollection<string> roles, TimeSpan valid,
        CancellationToken cancellationToken) => InviteAsync(account, roles, valid, firstManager: false, signUp: false, cancellationToken);

    internal ValueTask<Invitation?> SignUpAsync(string account, TimeSpan valid, CancellationToken cancellationToken) =>
        InviteAsync(account, [], valid, firstManager: false, signUp: true, cancellationToken);

    public ValueTask<Invitation?> InviteFirstManagerAsync(string account, TimeSpan valid, CancellationToken cancellationToken) =>
        InviteAsync(account, [], valid, firstManager: true, signUp: false, cancellationToken);

    private ValueTask<Invitation?> InviteAsync(string account, IReadOnlyCollection<string> roles, TimeSpan valid, bool firstManager,
        bool signUp, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null || !WebValueChecks.Fits(name, WebValueChecks.Email) || valid <= TimeSpan.Zero || roles.Any(static role => role.Length is 0 or > 100 || AccessMarks.IsMark(role)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<Invitation?>(null);
        }

        return InStore<Invitation?>(async (transaction, now, token) =>
        {
            await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
            AccessAccount? person = await transaction.FindPersonAsync(name, forUpdate: true, token).ConfigureAwait(false);
            IReadOnlyList<string> held = await transaction.ReadRolesAsync(person?.Number ?? 0, token).ConfigureAwait(false);
            bool live = await transaction.HasLiveResetCodeAsync(person?.Number ?? 0, token).ConfigureAwait(false);
            bool joining = held.Contains(AccessMarks.Joining, StringComparer.Ordinal);
            if (person is null)
            {
                var fresh = new AccessAccount(0, Guid.NewGuid(), name, AccessMarks.Invited, string.Empty, -1, Guid.NewGuid(), Guid.NewGuid());
                person = fresh with { Number = await transaction.AddPersonAsync(fresh, token).ConfigureAwait(false) };
            }
            else if (joining ? signUp && (live || held.Any(static role => !AccessMarks.IsMark(role))) : person.PasswordHash != AccessMarks.Invited)
            {
                bool warn = await TakeTurnAsync(transaction, "warned:" + AccessTokens.DigestText(name), now, token).ConfigureAwait(false) == TimeSpan.Zero;
                if (warn)
                {
                    await transaction.WriteCounterAsync("no-invitation:" + AccessTokens.DigestText(name), new AttemptWindow(0, now), now + s_resetWindow, token)
                        .ConfigureAwait(false);
                }

                return new Invitation(null, known: warn);
            }
            else if (held.Contains(AccessMarks.Closed, StringComparer.Ordinal))
            {
                return new Invitation(null, known: false);
            }

            bool often = signUp
                ? await transaction.CountResetCodesAsync(person.Number, now - s_resetWindow, now + s_resetWindow, token).ConfigureAwait(false) >= InvitationsPerWindow
                : await TakeTurnAsync(transaction, "invited:" + AccessTokens.DigestText(name), now, token).ConfigureAwait(false) > TimeSpan.Zero;
            if (often)
            {
                return new Invitation(null, known: false);
            }

            if (!live)
            {
                foreach (string role in held.Where(static role => !AccessMarks.IsMark(role)))
                {
                    await transaction.RemoveRoleAsync(person.Number, role, token).ConfigureAwait(false);
                }
            }

            foreach (string role in roles)
            {
                await transaction.AddRoleAsync(person.Number, role, now, token).ConfigureAwait(false);
            }

            string code = AccessTokens.Create();
            await transaction.AddResetCodeAsync(AccessTokens.Digest(code)!, new PasswordReset(person.Number, firstManager ? FirstManagerVersion(person) : person.CredentialVersion, now),
                now + valid, token).ConfigureAwait(false);
            return new Invitation(code, known: false);
        }, cancellationToken);
    }

    public ValueTask<bool> HasActiveHolderAsync(string role, CancellationToken cancellationToken) =>
        InStore(async (transaction, _, token) =>
        {
            return await IsPlaceTakenAsync(transaction, role, except: null, token).ConfigureAwait(false);
        }, cancellationToken);

    public ValueTask<IReadOnlyList<PersonListing>> ListPeopleAsync(long after, int count, CancellationToken cancellationToken) =>
        InStore<IReadOnlyList<PersonListing>>(async (transaction, _, token) =>
        {
            var found = new List<PersonListing>();
            foreach (AccessAccount person in await transaction.ListPeopleAsync(Math.Max(after, 0), Math.Clamp(count, 1, 100), token).ConfigureAwait(false))
            {
                IReadOnlyList<string> roles = await transaction.ReadRolesAsync(person.Number, token).ConfigureAwait(false);
                found.Add(new PersonListing(person.Number, person.Name,
                    person.PasswordHash == AccessMarks.Invited || roles.Contains(AccessMarks.Joining, StringComparer.Ordinal),
                    roles.Contains(AccessMarks.Closed, StringComparer.Ordinal), [.. roles.Where(static role => !AccessMarks.IsMark(role))]));
            }

            return found;
        }, cancellationToken);

    public ValueTask<PeopleChange> ChangeRoleAsync(long number, string role, bool give, string manager, CancellationToken cancellationToken) =>
        InStore(async (transaction, now, token) =>
        {
            await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
            if (AccessMarks.IsMark(role) || await transaction.FindPersonAsync(number, forUpdate: true, token).ConfigureAwait(false) is null)
            {
                return PeopleChange.NoPerson;
            }

            if (give)
            {
                await transaction.AddRoleAsync(number, role, now, token).ConfigureAwait(false);
                return PeopleChange.Done;
            }

            if (role == manager && await IsLastManagerAsync(transaction, number, manager, token).ConfigureAwait(false))
            {
                return PeopleChange.LastManager;
            }

            await transaction.RemoveRoleAsync(number, role, token).ConfigureAwait(false);
            return PeopleChange.Done;
        }, cancellationToken);

    public ValueTask<PeopleChange> CloseAsync(long number, bool close, string manager, CancellationToken cancellationToken) =>
        InStore(async (transaction, now, token) =>
        {
            await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
            if (await transaction.FindPersonAsync(number, forUpdate: true, token).ConfigureAwait(false) is not { } person)
            {
                return PeopleChange.NoPerson;
            }

            if (!close)
            {
                await transaction.RemoveRoleAsync(number, AccessMarks.Closed, token).ConfigureAwait(false);
                return PeopleChange.Done;
            }

            if (await IsLastManagerAsync(transaction, number, manager, token).ConfigureAwait(false))
            {
                return PeopleChange.LastManager;
            }

            await transaction.AddRoleAsync(number, AccessMarks.Closed, now, token).ConfigureAwait(false);
            await transaction.RemoveSessionsAsync(number, null, token).ConfigureAwait(false);
            await transaction.CancelProgramKeysAsync(number, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with { CredentialVersion = Guid.NewGuid(), ChallengeVersion = Guid.NewGuid() }, token)
                .ConfigureAwait(false);
            return PeopleChange.Done;
        }, cancellationToken);

    public ValueTask<PeopleChange> EndSessionsAsync(long number, CancellationToken cancellationToken) =>
        InStore(async (transaction, _, token) =>
        {
            if (await transaction.FindPersonAsync(number, forUpdate: true, token).ConfigureAwait(false) is not { } person)
            {
                return PeopleChange.NoPerson;
            }

            await transaction.RemoveSessionsAsync(number, null, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with { ChallengeVersion = Guid.NewGuid() }, token).ConfigureAwait(false);
            return PeopleChange.Done;
        }, cancellationToken);

    private static async ValueTask<bool> IsLastManagerAsync(IAccessTransaction transaction, long number, string manager,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<long> active = await ActiveHoldersAsync(transaction, manager, cancellationToken).ConfigureAwait(false);
        return active.Contains(number) && active.Count == 1;
    }

    private static async ValueTask<IReadOnlyList<long>> ActiveHoldersAsync(IAccessTransaction transaction, string role,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<long> holders = await transaction.RoleHoldersAsync(role, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<long> closed = await transaction.RoleHoldersAsync(AccessMarks.Closed, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<long> joining = await transaction.RoleHoldersAsync(AccessMarks.Joining, cancellationToken).ConfigureAwait(false);
        var active = new List<long>();
        foreach (long number in holders.Except(closed).Except(joining))
        {
            if (await transaction.FindPersonAsync(number, forUpdate: false, cancellationToken).ConfigureAwait(false) is { } person &&
                person.PasswordHash != AccessMarks.Invited && person.SealedPhone.Length > 0)
            {
                active.Add(number);
            }
        }

        return active;
    }

    private static async ValueTask<TimeSpan> TakeTurnAsync(IAccessTransaction transaction, string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        AttemptWindow? window = await transaction.FindCounterAsync(key, cancellationToken).ConfigureAwait(false);
        DateTimeOffset until = window is not null && window.Until > now && window.Until <= now + s_resetWindow ? window.Until : now + s_resetWindow;
        int sent = window is not null && window.Until == until ? window.Tries : 0;
        if (sent >= InvitationsPerWindow)
        {
            return until - now;
        }

        await transaction.WriteCounterAsync(key, new AttemptWindow(sent + 1, until), until, cancellationToken).ConfigureAwait(false);
        return TimeSpan.Zero;
    }
}
