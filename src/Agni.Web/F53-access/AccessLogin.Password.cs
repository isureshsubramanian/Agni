using System.Net;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    public ValueTask<AccessResult> CheckPasswordAsync(
        string account, string password, IPAddress? network, CancellationToken cancellationToken) =>
        CheckPasswordAsync(account, password, network, new SignInExtras(), cancellationToken);

    internal async ValueTask<AccessResult> CheckPasswordAsync(
        string account, string password, IPAddress? network, SignInExtras extras, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null || !AccessPasswords.Fits(password, minimum: 1))
            return new(AccessStatus.InvalidInput);

        SolvedPuzzle? solved = _puzzles.Check(name, extras.Puzzle, extras.Solution, AccessTime.Now(_clock));
        PasswordAttempt attempt = await InStore(async (transaction, now, token) =>
        {
            AccessAccount? person = await transaction.FindPersonAsync(name, forUpdate: false, token).ConfigureAwait(false);
            var keys = PasswordAttemptKeys.For(name, person?.CredentialVersion ?? Guid.Empty, network);
            if (_browsers.CounterFor(person, extras.KnownBrowser, now) is { } counter)
                keys = keys.OfBrowser(counter);

            PasswordReservation place = await keys.ReserveAsync(transaction, now, solved, token).ConfigureAwait(false);
            return place.PuzzleAfter is { } tries
                ? new PasswordAttempt(AccessStatus.PuzzleRequired, Puzzle: _puzzles.Create(name, Puzzles.BitsFor(tries), Puzzles.Parts, now))
                : new PasswordAttempt(place.Wait > TimeSpan.Zero ? AccessStatus.SlowDown : AccessStatus.Accepted, person, keys, place.Wait);
        }, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Keys: { } reserved })
            return new(attempt.Status, retryAfter: attempt.RetryAfter) { Puzzle = attempt.Puzzle };

        PasswordOwner owner = reserved.IsKnownBrowser ? PasswordOwner.Person(name) : PasswordOwner.Visitor(network);
        var (entered, (correct, replacement)) = await PasswordWork.RunAsync(owner, () =>
        {
            bool matches = AccessPasswords.Verify(attempt.Account?.PasswordHash, password, out bool upgrade);
            return (matches, upgrade ? AccessPasswords.Hash(password) : null);
        }, cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        return await InStore(async (transaction, now, token) =>
        {
            if (!correct || attempt.Account is not { } original ||
                await transaction.FindPersonAsync(name, forUpdate: true, token).ConfigureAwait(false) is not { } person ||
                person.CredentialVersion != original.CredentialVersion ||
                person.ChallengeVersion != original.ChallengeVersion ||
                await AccessMarks.IsClosedAsync(transaction, person.Number, token).ConfigureAwait(false))
                return new AccessResult(AccessStatus.Rejected);

            if (await _cookies.CreateAsync(transaction, now, CookieProtection.Challenge, token).ConfigureAwait(false) is not { } challenge)
                return new AccessResult(AccessStatus.Rejected);

            if (replacement is not null && person.PasswordHash == original.PasswordHash)
                await transaction.UpdatePersonAsync(person with { PasswordHash = replacement }, token).ConfigureAwait(false);

            await transaction.AddChallengeAsync(challenge.Digest, new LoginChallenge(person.Number, person.ChallengeVersion, reserved),
                now.AddMinutes(5), token).ConfigureAwait(false);
            return new AccessResult(AccessStatus.Accepted, challenge.Value);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<AccessResult> ChangePasswordAsync(AccessSession session, string oldPassword,
        string newPassword, IPAddress? network, CancellationToken cancellationToken)
    {
        if (!AccessPasswords.Fits(oldPassword, minimum: 1) || !GoodPassword(newPassword))
            return new(AccessStatus.InvalidInput);

        PasswordAttempt attempt = await ReserveForSessionAsync(session, network, secondProof: false, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: AccessStatus.Accepted, Account: { } original, Keys: { } keys })
            return new(attempt.Status, retryAfter: attempt.RetryAfter);

        var (entered, fresh) = await PasswordWork.RunAsync(PasswordOwner.Person(original.Name), () =>
            AccessPasswords.Verify(original.PasswordHash, oldPassword, out _) ? AccessPasswords.Hash(newPassword) : null,
            cancellationToken).ConfigureAwait(false);
        if (!entered)
            return Busy();

        if (fresh is null)
            return new(AccessStatus.Rejected);

        AccessChange? change = await InStore(async (transaction, now, token) =>
        {
            if (await LockSessionAsync(transaction, session.Digest, token).ConfigureAwait(false) is not { Person: var person } ||
                person.CredentialVersion != original.CredentialVersion)
                return null;

            await transaction.RemoveSessionsAsync(person.Number, session.Digest, token).ConfigureAwait(false);
            await transaction.UpdatePersonAsync(person with
            {
                PasswordHash = fresh,
                CredentialVersion = Guid.NewGuid(),
                ChallengeVersion = Guid.NewGuid()
            }, token).ConfigureAwait(false);
            await keys.ClearAsync(transaction, token).ConfigureAwait(false);
            return new AccessChange(person.Name, AccessChangeKind.PasswordChanged, now);
        }, cancellationToken).ConfigureAwait(false);
        return new(Report(change));
    }

    private static AccessResult Busy() => new(AccessStatus.Busy, retryAfter: TimeSpan.FromSeconds(2));
}
