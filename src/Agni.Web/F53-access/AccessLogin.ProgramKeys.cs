using System.Net;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    internal const int KeysPerPerson = 10;

    internal const int LongestKeyDays = 365;

    internal const int LongestKeyName = 100;

    internal async ValueTask<MadeKey> MakeKeyAsync(long person, string name, IReadOnlyCollection<string> rights, int days, CancellationToken cancellationToken)
    {
        string shown = name.Trim();
        string[] given = [.. rights.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (shown.Length is 0 or > LongestKeyName || !StoresExactly(shown) || shown.Any(static letter => letter is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) || days is < 1 or > LongestKeyDays || given.Length == 0 || given.Any(static right => right.Length is 0 or > 100))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new MadeKey(KeyChange.WrongInput);
        }

        string secret = AccessTokens.Create();
        (MadeKey made, AccessChange? change) = await InStore<(MadeKey, AccessChange?)>(async (transaction, now, token) =>
        {
            await AccessMarks.LockRolesAsync(transaction, now, token).ConfigureAwait(false);
            if (await transaction.FindPersonAsync(person, forUpdate: true, token).ConfigureAwait(false) is not { } owner || owner.PasswordHash == AccessMarks.Invited ||
                await AccessMarks.IsClosedAsync(transaction, person, token).ConfigureAwait(false))
            {
                return (new MadeKey(KeyChange.NoPerson), null);
            }

            if (await transaction.CountProgramKeysAsync(person, token).ConfigureAwait(false) >= KeysPerPerson)
            {
                return (new MadeKey(KeyChange.TooMany), null);
            }

            var key = new ProgramKeyEntry(Guid.NewGuid(), person, shown, now, now.AddDays(days), given);
            await transaction.AddProgramKeyAsync(AccessTokens.Digest(secret)!, key, token).ConfigureAwait(false);
            return (new MadeKey(KeyChange.Done, key, secret), new AccessChange(owner.Name, AccessChangeKind.ProgramKeyMade, now) { KeyName = shown, KeyEnds = key.Expires });
        }, cancellationToken).ConfigureAwait(false);
        Report(change);
        return made;
    }

    internal ValueTask<IReadOnlyList<ProgramKeyEntry>> ListKeysAsync(string after, int count, CancellationToken cancellationToken) =>
        InStore((transaction, _, token) => transaction.ListProgramKeysAsync(after, Math.Clamp(count, 1, 100), token), cancellationToken);

    internal async ValueTask<bool> CancelKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        AccessChange? change = await InStore<AccessChange?>(async (transaction, now, token) =>
        {
            ProgramKeyEntry? key = await transaction.FindProgramKeyAsync(id, token).ConfigureAwait(false);
            if (key is null || !await transaction.CancelProgramKeyAsync(id, token).ConfigureAwait(false) ||
                await transaction.FindPersonAsync(key.Person, forUpdate: false, token).ConfigureAwait(false) is not { } owner)
            {
                return null;
            }

            return new AccessChange(owner.Name, AccessChangeKind.ProgramKeyCancelled, now) { KeyName = key.Name };
        }, cancellationToken).ConfigureAwait(false);
        return Report(change) == AccessStatus.Accepted;
    }

    internal ValueTask<ProgramKeyEntry?> FindKeyAsync(string secret, CancellationToken cancellationToken) =>
        AccessTokens.Digest(secret) is { } digest
            ? InStore((transaction, _, token) => transaction.FindProgramKeyAsync(digest, token), cancellationToken)
            : ValueTask.FromResult<ProgramKeyEntry?>(null);

    internal ValueTask<TimeSpan> CountWrongKeyAsync(IPAddress visitor, CancellationToken cancellationToken) =>
        InStore(async (transaction, now, token) =>
        {
            string counter = "program-key:" + PasswordAttemptKeys.NetworkName(visitor);
            TimeSpan wait = await AttemptLimit.PerWrongKey.WaitAsync(transaction, counter, now, token).ConfigureAwait(false);
            if (wait == TimeSpan.Zero)
            {
                await AttemptLimit.PerWrongKey.CountAsync(transaction, counter, now, token).ConfigureAwait(false);
            }

            return wait;
        }, cancellationToken);
}
