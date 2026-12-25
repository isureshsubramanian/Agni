using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private static readonly TimeSpan s_resetWindow = TimeSpan.FromMinutes(10);

    internal ValueTask<string?> IssueResetCodeAsync(string account, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<string?>(null);
        }

        return InStore((transaction, now) =>
        {
            var window = transaction.Read<ResetWindow>(name);
            ImmutableArray<DateTimeOffset> issued = window is null ? [] : [.. window.Issued.Where(time => (now - time).Duration() < s_resetWindow)];
            AccessAccount? person = transaction.Read<AccessAccount>(name);
            if (issued.Length >= 3 || person is null)
                return null;

            string code = AccessTokens.Create();
            transaction.Write(name, new ResetWindow(issued.Add(now)), now + s_resetWindow);
            transaction.Write(AccessTokens.Digest(code)!, new PasswordReset(name, person.CredentialVersion), now + s_resetWindow);
            return code;
        }, cancellationToken);
    }

    public async ValueTask<AccessStatus> FinishResetAsync(string resetCode, string newPassword,
        CancellationToken cancellationToken)
    {
        string? digest = AccessTokens.Digest(resetCode);
        if (digest is null || !GoodPassword(newPassword))
            return AccessStatus.InvalidInput;

        bool issued = await InStore((transaction, _) => ReadReset(transaction, digest) is not null,
            cancellationToken).ConfigureAwait(false);
        if (!issued)
            return AccessStatus.Rejected;

        var (entered, fresh) = await PasswordWork.RunAsync(() => AccessPasswords.Hash(newPassword), cancellationToken).ConfigureAwait(false);
        if (!entered || fresh is null)
            return AccessStatus.Busy;

        AccessChange? change = await InStore((transaction, now) =>
        {
            var reset = ReadReset(transaction, digest);
            if (reset is null || transaction.Read<AccessAccount>(reset.Account) is not { } person)
                return null;

            transaction.Write(reset.Account, RevokeSessions(transaction, person) with
            {
                PasswordHash = fresh,
                CredentialVersion = Guid.NewGuid(),
                ChallengeVersion = Guid.NewGuid()
            });
            transaction.Remove<PasswordReset>(digest);
            PasswordAttemptKeys.For(reset.Account, person.CredentialVersion, null).Clear(transaction);
            transaction.Remove<AttemptWindow>(FactorKey(reset.Account));
            return new AccessChange(reset.Account, AccessChangeKind.PasswordReset, now);
        }, cancellationToken).ConfigureAwait(false);
        return Report(change);
    }

    private static PasswordReset? ReadReset(IAccessTransaction transaction, string digest)
    {
        var reset = transaction.Read<PasswordReset>(digest);
        return reset is not null && transaction.Read<AccessAccount>(reset.Account)?.CredentialVersion == reset.CredentialVersion
            ? reset
            : null;
    }
}
