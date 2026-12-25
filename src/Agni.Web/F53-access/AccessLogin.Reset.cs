namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private const int ResetCodesPerWindow = 3;
    private static readonly TimeSpan s_resetWindow = TimeSpan.FromMinutes(10);

    internal ValueTask<string?> IssueResetCodeAsync(string account, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<string?>(null);
        }

        return InStore(async (transaction, now, token) =>
        {
            if (await transaction.FindPersonAsync(name, forUpdate: true, token).ConfigureAwait(false) is not { } person)
                return null;

            int issued = await transaction.CountResetCodesAsync(person.Number, now - s_resetWindow, now + s_resetWindow, token)
                .ConfigureAwait(false);
            if (issued >= ResetCodesPerWindow)
                return null;

            string code = AccessTokens.Create();
            await transaction.AddResetCodeAsync(AccessTokens.Digest(code)!, new PasswordReset(person.Number, person.CredentialVersion, now),
                now + s_resetWindow, token).ConfigureAwait(false);
            return code;
        }, cancellationToken);
    }

    public async ValueTask<AccessStatus> FinishResetAsync(string resetCode, string newPassword,
        CancellationToken cancellationToken)
    {
        string? digest = AccessTokens.Digest(resetCode);
        if (digest is null || !GoodPassword(newPassword))
            return AccessStatus.InvalidInput;

        bool issued = await InStore(async (transaction, _, token) =>
            await ReadResetAsync(transaction, digest, forUpdate: false, token).ConfigureAwait(false) is not null,
            cancellationToken).ConfigureAwait(false);
        if (!issued)
            return AccessStatus.Rejected;

        var (entered, fresh) = await PasswordWork.RunAsync(() => AccessPasswords.Hash(newPassword), cancellationToken).ConfigureAwait(false);
        if (!entered || fresh is null)
            return AccessStatus.Busy;

        AccessChange? change = await InStore(async (transaction, now, token) =>
        {
            if (await ReadResetAsync(transaction, digest, forUpdate: true, token).ConfigureAwait(false) is not { } person)
                return null;

            await transaction.RemoveSessionsAsync(person.Number, null, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with
            {
                PasswordHash = fresh,
                CredentialVersion = Guid.NewGuid(),
                ChallengeVersion = Guid.NewGuid()
            }, token).ConfigureAwait(false);
            await transaction.UseResetCodeAsync(digest, token).ConfigureAwait(false);
            await transaction.RemoveCounterAsync(FactorKey(person.Name), token).ConfigureAwait(false);
            await PasswordAttemptKeys.For(person.Name, person.CredentialVersion, null).ClearAsync(transaction, token).ConfigureAwait(false);
            return new AccessChange(person.Name, AccessChangeKind.PasswordReset, now);
        }, cancellationToken).ConfigureAwait(false);
        return Report(change);
    }

    private static async ValueTask<AccessAccount?> ReadResetAsync(IAccessTransaction transaction, string digest, bool forUpdate,
        CancellationToken cancellationToken)
    {
        if (await transaction.FindResetCodeAsync(digest, forUpdate, cancellationToken).ConfigureAwait(false) is not { } reset ||
            await transaction.FindPersonAsync(reset.Person, forUpdate, cancellationToken).ConfigureAwait(false) is not { } person)
            return null;

        return person.CredentialVersion == reset.CredentialVersion ? person : null;
    }
}
