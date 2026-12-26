using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using Agni.TestRunner;
using Agni.Web.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Agni.Web.Tests.Access;

internal static class LoginTests
{
    [Test]
    private static async Task EnforcesPasswordLengthAndCommonPasswordHook(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var login = fixture.NewLogin(password => password == "very common");
        (string Password, bool Accepted)[] cases =
        [
            ("1234567", false), ("12345678", true), (new string('x', 64), true),
            ("       #", true), (new string('x', 129), false), ("very common", false)
        ];

        Check.Equal(38_451, CommonPasswords.Count, "the list");
        Check.True(await fixture.NewLogin().EnrollAsync("listed", "PassWord1", cancellationToken).ConfigureAwait(false) is null, "the list is used without being asked for");
        for (int index = 0; index < cases.Length; index++)
        {
            var result = await login.EnrollAsync($"user{index}", cases[index].Password, cancellationToken).ConfigureAwait(false);
            Check.Equal(cases[index].Accepted, result is not null);
        }
    }

    [Test]
    private static async Task PasswordAloneCannotAuthorizeAndWrongPasswordsMatchUnknownAccounts(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        foreach (string account in new[] { LoginFixture.Account, "unknown@example.com" })
        {
            var wrong = await fixture.Login.CheckPasswordAsync(account, "wrong password", LoginFixture.Network, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Rejected, wrong.Status);
            Check.True(wrong.Value is null, "Rejected credentials must return no challenge.");
        }

        var pending = await fixture.Start(cancellationToken).ConfigureAwait(false);
        Check.True(await fixture.Login.FindSessionAsync(pending, cancellationToken).ConfigureAwait(false) is null, "A challenge cookie must not authorize a session.");
        string forgedSession = pending[0].Replace(AccessCookies.ChallengeName, AccessCookies.SessionName, StringComparison.Ordinal);
        Check.True(await fixture.Login.FindSessionAsync([forgedSession], cancellationToken).ConfigureAwait(false) is null, "Changing the name on a challenge must not make it a session.");
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        var expired = await fixture.Login.CompleteSignInAsync(pending, "000000", cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Rejected, expired.Status);

        for (int index = 0; index < 4; index++)
            await fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken).ConfigureAwait(false);

        var challenge = await fixture.TryPassword(LoginFixture.Password, "198.51.100.1", cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, challenge.Status);
        var blocked = await fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.SlowDown, blocked.Status);
        var signedIn = await fixture.Login.CompleteSignInAsync([AccessCookies.ChallengeName + "=" + challenge.Value],
            enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, signedIn.Status);
        var cleared = await fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Rejected, cleared.Status);
    }

    [Test]
    private static async Task UpgradesLegacyIdentityHashes(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        foreach (int rounds in new[] { 10_000, 20_000 })
        {
            string previous = new PasswordHasher<object>(Options.Create(new PasswordHasherOptions { IterationCount = rounds }))
                .HashPassword(new object(), LoginFixture.Password);
            await fixture.Peek(async (transaction, token) =>
            {
                var account = (await transaction.FindPersonAsync(LoginFixture.Account, forUpdate: true, token).ConfigureAwait(false))!;
                await transaction.UpdatePersonAsync(account with { PasswordHash = previous }, token).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);

            var rejected = await fixture.Login.CheckPasswordAsync(LoginFixture.Account, "incorrect", LoginFixture.Network, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Rejected, rejected.Status);
            await fixture.Start(cancellationToken).ConfigureAwait(false);

            var upgraded = await ReadAccount(fixture, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Account missing.");
            byte[] hash = Convert.FromBase64String(upgraded.PasswordHash);
            Check.Equal(2, BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(1)));
            Check.Equal(220_000, BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(5)));
        }
    }

    [Test]
    private static async Task ConcurrentPasswordChecksShareAnAtomicNetworkLimit(CancellationToken cancellationToken)
    {
        (string First, string Second, string Neighbour)[] networks =
        [
            ("192.0.2.1", "::ffff:192.0.2.1", "192.0.2.2"),
            ("2001:db8:1:1::1", "2001:db8:1:ffff::2", "2001:db8:2:1::1")
        ];
        foreach (var (first, second, neighbour) in networks)
        {
            using var fixture = new LoginFixture();
            var checks = Enumerable.Range(0, 24).Select(index => fixture.NewLogin().CheckPasswordAsync(
                LoginFixture.Account, "wrong", IPAddress.Parse(index % 2 == 0 ? first : second),
                cancellationToken).AsTask());
            var results = await Task.WhenAll(checks).ConfigureAwait(false);
            Check.Equal(5, results.Count(result => result.Status == AccessStatus.Rejected));
            Check.Equal(19, results.Count(result => result.Status == AccessStatus.SlowDown));
            for (int seconds = 2; seconds <= 1024; seconds *= 2)
            {
                var blocked = await fixture.Login.CheckPasswordAsync(LoginFixture.Account, "wrong", IPAddress.Parse(first), cancellationToken).ConfigureAwait(false);
                int delay = Math.Min(seconds, 900);
                Check.Equal(AccessStatus.SlowDown, blocked.Status);
                Check.Equal(TimeSpan.FromSeconds(delay), blocked.RetryAfter);
                fixture.Clock.Advance(TimeSpan.FromSeconds(delay));
                var allowed = await fixture.Login.CheckPasswordAsync(LoginFixture.Account, "wrong", IPAddress.Parse(first), cancellationToken).ConfigureAwait(false);
                Check.Equal(AccessStatus.Rejected, allowed.Status);
            }

            var outside = await fixture.TryPassword("wrong", neighbour, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Rejected, outside.Status);
        }
    }

    [Test]
    private static async Task ConcurrentNetworksShareTheAccountLimit(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        const string unknown = "unknown@example.com";
        foreach (string account in new[] { LoginFixture.Account, unknown })
        {
            var checks = Enumerable.Range(1, 56).Select(index =>
                fixture.TryPassword("incorrect", $"198.51.100.{index}", cancellationToken, account).AsTask());
            var results = await Task.WhenAll(checks).ConfigureAwait(false);
            Check.Equal(50, results.Count(result => result.Status == AccessStatus.Rejected), account);
            Check.Equal(6, results.Count(result => result.Status == AccessStatus.PuzzleRequired), account);
        }

        int network = 0;
        string Network() => $"203.0.113.{++network}";
        ValueTask<AccessResult> Right(SignInExtras extras, string account = LoginFixture.Account) =>
            fixture.TryPassword(LoginFixture.Password, Network(), extras, cancellationToken, account);
        string Text(SignInExtras extras, int at, string part) => extras.Puzzle![..at] + part + extras.Puzzle[(at + part.Length)..];
        SignInExtras used = await fixture.Solved(cancellationToken).ConfigureAwait(false);
        (string Name, Func<Task<AccessResult>> Try, AccessStatus Expected)[] rows =
        [
            ("the right password without a solution", async () => await Right(new()).ConfigureAwait(false), AccessStatus.PuzzleRequired),
            ("a right solution", async () => await Right(used).ConfigureAwait(false), AccessStatus.Accepted),
            ("the same solution again", async () => await Right(used).ConfigureAwait(false), AccessStatus.PuzzleRequired),
            ("the same solution in small letters", async () => await Right(used with { Puzzle = used.Puzzle!.ToLowerInvariant() }).ConfigureAwait(false), AccessStatus.PuzzleRequired),
            ("a right solution with a wrong password", async () => await fixture.TryPassword("incorrect", Network(), await fixture.Solved(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false), AccessStatus.Rejected),
            ("a right solution for an unknown address", async () => await Right(await fixture.Solved(cancellationToken, unknown).ConfigureAwait(false), unknown).ConfigureAwait(false), AccessStatus.Rejected),
            ("a solution made for another address", async () => await Right(await fixture.Solved(cancellationToken, unknown).ConfigureAwait(false)).ConfigureAwait(false), AccessStatus.PuzzleRequired),
            ("a puzzle made easier by hand", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); return await Right(solved with { Puzzle = Text(solved, 16, "00") }).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("a puzzle made longer by hand", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); return await Right(solved with { Puzzle = Text(solved, 0, "00FF") }).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("a solution with one part missing", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); return await Right(solved with { Solution = solved.Solution!.Split('-')[0] }).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("a solution with one part too many", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); return await Right(solved with { Solution = solved.Solution + "-1" }).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("a solution that is no number", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); return await Right(solved with { Solution = "x-\u0661" }).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("a solution just in time", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); fixture.Clock.Advance(TimeSpan.FromSeconds(119)); return await Right(solved).ConfigureAwait(false); }, AccessStatus.Accepted),
            ("a solution after two minutes", async () => { var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false); fixture.Clock.Advance(TimeSpan.FromSeconds(120)); return await Right(solved).ConfigureAwait(false); }, AccessStatus.PuzzleRequired),
            ("one solution on two servers at the same moment", async () =>
            {
                var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false);
                string[] networks = [Network(), Network()];
                var both = await Task.WhenAll(networks.Select(from => Task.Run(async () => await fixture.NewLogin()
                    .CheckPasswordAsync(LoginFixture.Account, LoginFixture.Password, IPAddress.Parse(from), solved, cancellationToken).ConfigureAwait(false), cancellationToken))).ConfigureAwait(false);
                Check.Equal(1, both.Count(result => result.Status == AccessStatus.Accepted));
                return both.Single(result => result.Status != AccessStatus.Accepted);
            }, AccessStatus.PuzzleRequired)
        ];
        foreach (var (name, attempt, expected) in rows)
            Check.Equal(expected, (await attempt().ConfigureAwait(false)).Status, name);

        var costs = new HashSet<string>(StringComparer.Ordinal);
        foreach (string account in new[] { LoginFixture.Account, unknown })
        {
            foreach (SignInExtras extras in new[] { new SignInExtras(), await fixture.Solved(cancellationToken, account).ConfigureAwait(false) })
            {
                var counting = new CountingStore(fixture.Store);
                await fixture.NewLogin(counting).CheckPasswordAsync(account, "incorrect", IPAddress.Parse(Network()), extras, cancellationToken).ConfigureAwait(false);
                costs.Add((extras.Puzzle is null) + " " + counting);
            }
        }

        Check.Equal(2, costs.Count, "known and unknown addresses cost the same database work: " + string.Join(", ", costs));
        await KnownBrowsersPassTheAttack(fixture, enrolled, cancellationToken).ConfigureAwait(false);
        foreach (var (tries, bits) in new[] { (50, 15), (199, 15), (200, 16), (799, 16), (800, 17), (1_000_000, 17) })
            Check.Equal(bits, PuzzleLevels.Product.BitsFor(tries), tries + " tries");

        fixture.Clock.Advance(TimeSpan.FromHours(2));
        Check.Equal(AccessStatus.Accepted, (await Right(new()).ConfigureAwait(false)).Status, "after a quiet hour nobody gets a puzzle");
    }

    private static async Task KnownBrowsersPassTheAttack(LoginFixture fixture, AccountEnrollment enrolled, CancellationToken cancellationToken)
    {
        int network = 0;
        int code = 0;
        string password = LoginFixture.Password;
        string Network() => $"192.0.2.{100 + ++network}";
        async Task<(string Mark, AccessSession Session)> SignIn()
        {
            await fixture.Attack(1_000, cancellationToken).ConfigureAwait(false);
            var solved = await fixture.Solved(cancellationToken).ConfigureAwait(false);
            var first = await fixture.TryPassword(password, Network(), solved, cancellationToken).ConfigureAwait(false);
            var second = await fixture.Login.CompleteSignInAsync([AccessCookies.ChallengeName + "=" + first.Value], enrolled.RecoveryCodes[code++], cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Accepted, second.Status);
            var session = await fixture.Login.FindSessionAsync([AccessCookies.SessionName + "=" + second.Value], cancellationToken).ConfigureAwait(false);
            return (second.KnownBrowser!, session!);
        }

        async Task<AccessStatus> Try(string mark, string with, string account = LoginFixture.Account) =>
            (await fixture.TryPassword(with, Network(), new SignInExtras(KnownBrowser: mark), cancellationToken, account).ConfigureAwait(false)).Status;
        var (known, lease) = await SignIn().ConfigureAwait(false);
        await fixture.Attack(1_000, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, await Try(known, password).ConfigureAwait(false), "a known browser needs no puzzle");
        Check.Equal(AccessStatus.PuzzleRequired, await Try("", password).ConfigureAwait(false), "its sign-in does not end the puzzles of others");
        Check.Equal(AccessStatus.PuzzleRequired, await Try(known[..^1] + (known[^1] == '0' ? '1' : '0'), password).ConfigureAwait(false), "a changed marker");
        Check.Equal(AccessStatus.PuzzleRequired, await Try(known, password, "unknown@example.com").ConfigureAwait(false), "a marker of another person");
        for (int index = 0; index < 4; index++)
            Check.Equal(AccessStatus.Rejected, await Try(known, "incorrect").ConfigureAwait(false), "a stolen marker still needs the password");

        for (int seconds = 2; seconds <= 1024; seconds *= 2)
        {
            Check.Equal(AccessStatus.SlowDown, await Try(known, password).ConfigureAwait(false), "a stolen marker has five tries, whatever its network");
            fixture.Clock.Advance(TimeSpan.FromSeconds(Math.Min(seconds, 900) - 1));
            Check.Equal(AccessStatus.SlowDown, await Try(known, password).ConfigureAwait(false), $"and then waits {seconds} seconds");
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            Check.Equal(AccessStatus.Rejected, await Try(known, "incorrect").ConfigureAwait(false), "one try after the wait");
        }

        (string Name, Func<AccessSession, Task> End)[] ends =
        [
            ("signing out everywhere", async session => await fixture.Login.SignOutEverywhereAsync(session, cancellationToken).ConfigureAwait(false)),
            ("a new password during the attack", async session => Check.Equal(AccessStatus.Accepted, (await fixture.Login.ChangePasswordAsync(session, password, password = "new password", LoginFixture.Network, cancellationToken).ConfigureAwait(false)).Status)),
            ("a reset", async _ => await fixture.Login.FinishResetAsync((await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false))!, password = "newer password", cancellationToken).ConfigureAwait(false)),
            ("a phone restarted by a manager", async session =>
            {
                const string boss = "boss@example.com";
                AccountEnrollment manager = (await fixture.Login.EnrollAsync(boss, LoginFixture.Password, cancellationToken).ConfigureAwait(false))!;
                AccessResult step = await fixture.TryPassword(LoginFixture.Password, Network(), cancellationToken, boss).ConfigureAwait(false);
                AccessResult signedIn = await fixture.Login.CompleteSignInAsync([AccessCookies.ChallengeName + "=" + step.Value], manager.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
                AccessSession by = (await fixture.Login.FindSessionAsync([AccessCookies.SessionName + "=" + signedIn.Value], cancellationToken).ConfigureAwait(false))!;
                Check.Equal(PeopleChange.NotManager, (await fixture.Login.RestartPhoneAsync(by, "Manager", session.PersonNumber, personChecked: false, cancellationToken).ConfigureAwait(false)).Change, "without the role");
                await fixture.Login.ChangeRoleAsync(manager.PersonNumber, "Manager", give: true, "Manager", cancellationToken).ConfigureAwait(false);
                PhoneRestart restart = await fixture.Login.RestartPhoneAsync(by, "Manager", session.PersonNumber, personChecked: false, cancellationToken).ConfigureAwait(false);
                enrolled = (await fixture.Login.FinishPhoneRestartAsync(restart.Code!, password, cancellationToken).ConfigureAwait(false))!;
                code = 0;
            }),
            ("a manager ending the sessions", async session => await fixture.Login.EndSessionsAsync(session.PersonNumber, cancellationToken).ConfigureAwait(false)),
            ("a new phone", async session =>
            {
                AccessResult secret = await fixture.Login.StartPhoneEnrollmentAsync(session, password, enrolled.RecoveryCodes[code++], LoginFixture.Network, cancellationToken).ConfigureAwait(false);
                Check.Equal(AccessStatus.Accepted, await fixture.Login.ConfirmPhoneEnrollmentAsync(session, PhoneNow(fixture, Convert.FromHexString(secret.Value!)), cancellationToken).ConfigureAwait(false));
            }),
            ("180 days", _ => { fixture.Clock.Advance(TimeSpan.FromDays(180)); return Task.CompletedTask; }),
            ("closing and opening again", async session =>
            {
                Check.Equal(PeopleChange.Done, await fixture.Login.CloseAsync(session.PersonNumber, close: true, "Manager", cancellationToken).ConfigureAwait(false));
                await fixture.Login.CloseAsync(session.PersonNumber, close: false, "Manager", cancellationToken).ConfigureAwait(false);
            })
        ];
        foreach (var (name, end) in ends)
        {
            var (mark, session) = await SignIn().ConfigureAwait(false);
            Check.Equal(AccessStatus.Accepted, await Try(mark, password).ConfigureAwait(false), name + ": known before");
            await end(session).ConfigureAwait(false);
            await fixture.Attack(1_000, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.PuzzleRequired, await Try(mark, password).ConfigureAwait(false), name + " ends the marker");
        }

        password = LoginFixture.Password;
        Check.True(await fixture.Login.IsSessionActiveAsync(lease, cancellationToken).ConfigureAwait(false) is false, "the first session ended too");
        string reset = (await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false))!;
        Check.Equal(AccessStatus.Accepted, await fixture.Login.FinishResetAsync(reset, password, cancellationToken).ConfigureAwait(false));
    }

    [Test]
    private static async Task PhoneCodesMatchRfc6238AndWorkOnceAcrossChallenges(CancellationToken cancellationToken)
    {
        (long UnixSeconds, string Expected)[] vectors =
        [
            (59, "287082"), (1_111_111_109, "081804"), (1_111_111_111, "050471"),
            (1_234_567_890, "005924"), (2_000_000_000, "279037"), (20_000_000_000, "353130")
        ];
        foreach (var (seconds, expected) in vectors)
            Check.Equal(expected, PhoneCodes.Generate("12345678901234567890"u8, seconds / 30));

        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string[] first = await fixture.Start(cancellationToken).ConfigureAwait(false);
        string[] second = await fixture.Start(cancellationToken).ConfigureAwait(false);
        string code = PhoneCodes.Generate(Convert.FromHexString(enrolled.PhoneSecret), fixture.Clock.GetUtcNow().ToUnixTimeSeconds() / 30 + 1);
        var results = await Task.WhenAll(new[] { first, second }.Select(challenge => Task.Run(async () =>
            await fixture.NewLogin().CompleteSignInAsync(challenge, code, cancellationToken).ConfigureAwait(false),
            cancellationToken))).ConfigureAwait(false);
        Check.Equal(1, results.Count(result => result.Status == AccessStatus.Accepted));
        Check.Equal(1, results.Count(result => result.Status == AccessStatus.Rejected));
    }

    [Test]
    private static async Task FactorGuessesAreLimitedAcrossChallenges(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string[] first = await fixture.Start(cancellationToken).ConfigureAwait(false);
        string[] second = await fixture.Start(cancellationToken).ConfigureAwait(false);
        var checks = Enumerable.Range(0, 30).Select(index => fixture.NewLogin()
            .CompleteSignInAsync(index % 2 == 0 ? first : second, "invalid", cancellationToken).AsTask());
        var results = await Task.WhenAll(checks).ConfigureAwait(false);
        Check.Equal(5, results.Count(result => result.Status == AccessStatus.Rejected));
        Check.Equal(25, results.Count(result => result.Status == AccessStatus.SlowDown));

        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        var result = await fixture.Login.CompleteSignInAsync(second, enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, result.Status);
        var replay = await fixture.Login.CompleteSignInAsync(first, enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Rejected, replay.Status);
    }

    [Test]
    private static async Task PersistsOnlyEncryptedOrHashedCredentials(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string[] headers = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        string payload = headers[0][(AccessCookies.SessionName.Length + 1)..];
        string number = payload.Substring(32, 64);
        await fixture.Peek(async (transaction, token) =>
        {
            var person = (await transaction.FindPersonAsync(LoginFixture.Account, forUpdate: false, token).ConfigureAwait(false))!;
            var key = (await transaction.FindNewestCookieKeyAsync(token).ConfigureAwait(false))!;
            Check.Equal(nameof(AccessAccount), person.ToString());
            Check.Equal(nameof(CookieSigningKey), key.ToString());
            Check.Equal(nameof(PendingPhone), new PendingPhone(person.SealedPhone, person.CredentialVersion, fixture.Clock.GetUtcNow()).ToString());
            Check.True(person.SealedPhone != enrolled.PhoneSecret, "The phone secret must be encrypted in storage.");
            Check.True(!await transaction.HasRecoveryCodeAsync(person.Number, enrolled.RecoveryCodes[1], token).ConfigureAwait(false), "The raw recovery code must be absent from storage.");
            Check.True(await transaction.HasRecoveryCodeAsync(person.Number, AccessTokens.Digest(enrolled.RecoveryCodes[1])!, token).ConfigureAwait(false), "The unused recovery code digest must be present.");
            Check.Equal(60, Convert.FromBase64String(key.SealedKey).Length);
            Check.True(await transaction.FindSessionAsync(number, forUpdate: false, token).ConfigureAwait(false) is null, "The raw session number must be absent from storage.");
            Check.True(await transaction.FindSessionAsync(AccessTokens.Digest(number)!, forUpdate: false, token).ConfigureAwait(false) is not null, "The session digest must identify the stored session.");
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task RefusesAmbiguousOrUnsignedSessionCookies(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string valid = (await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false))[0];
        string otherCase = valid.Replace("__Host-session", "__host-session", StringComparison.Ordinal);
        string[][] refused =
        [
            [otherCase], [valid, otherCase], [valid, valid], [valid + "; " + valid],
            [valid + "; __Host-session"], [valid + ", " + valid], [valid[..^64]],
            [valid[..^64] + new string('0', 64)], [valid[..^1] + (valid[^1] == '0' ? "1" : "0")]
        ];
        foreach (string[] headers in refused)
            Check.True(await fixture.Login.FindSessionAsync(headers, cancellationToken).ConfigureAwait(false) is null, "An ambiguous or invalid cookie must be refused.");

        foreach (string header in new[] { "other=1; " + valid, "consent=a,b; " + valid, valid + "; consent=a,b" })
            Check.True(await fixture.Login.FindSessionAsync([header], cancellationToken).ConfigureAwait(false) is not null, "An unrelated cookie must coexist with a valid session cookie.");

        string madeUp = new string('A', 156);
        (string Name, Func<int, string> Cookie, int Most)[] forged =
        [
            ("a wrong signature under the real key", at => valid[..^4] + (Convert.ToInt32(valid[^4..], 16) ^ (at + 1)).ToString("X4", CultureInfo.InvariantCulture), 1),
            ("a made-up key", at => AccessCookies.SessionName + "=" + (at + 0x1000).ToString("X4", CultureInfo.InvariantCulture) + madeUp, 1),
            ("no cookie at all", _ => "other=1", 0)
        ];
        foreach (var (name, cookie, most) in forged)
        {
            var counting = new CountingStore(fixture.Store);
            AccessLogin asked = fixture.NewLogin(counting);
            for (int at = 0; at < 200; at++)
            {
                Check.True(await asked.IdentifyAsync([cookie(at)], cancellationToken).ConfigureAwait(false) is null, name + " is nobody");
                Check.True(await asked.FindSessionAsync([cookie(at)], cancellationToken).ConfigureAwait(false) is null, name + " has no session");
            }

            Check.True(counting.Transactions <= most, name + ": 400 tries cost " + counting + ", at most " + most + " wanted.");
            Check.True(await asked.IdentifyAsync([valid], cancellationToken).ConfigureAwait(false) is not null, name + ": the real person still gets in");
        }

        CookieOptions options = AccessCookies.SessionOptions();
        Check.True(options.Secure && options.HttpOnly && options.Domain is null, "The session cookie must be secure, HTTP only, and host only.");
        Check.Equal(SameSiteMode.Lax, options.SameSite);
        Check.Equal("/", options.Path);
    }

    [Test]
    private static async Task SignsWithSharedRotatingKeysAndAcceptsThePreviousKey(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        await fixture.Start(cancellationToken).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromDays(90) - TimeSpan.FromMinutes(1));
        string[] old = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var copy = fixture.NewLogin();
        var challenge = await copy.CheckPasswordAsync(LoginFixture.Account, LoginFixture.Password, LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        var fresh = await copy.CompleteSignInAsync([AccessCookies.ChallengeName + "=" + challenge.Value],
            enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, fresh.Status);
        int start = AccessCookies.SessionName.Length + 1;
        Check.True(old[0].Substring(start, 32) != fresh.Value![..32], "The session cookie must identify a new signing key.");
        Check.True(await copy.FindSessionAsync(old, cancellationToken).ConfigureAwait(false) is not null, "The previous key must still validate its session.");
        Check.True(await fixture.Login.FindSessionAsync([AccessCookies.SessionName + "=" + fresh.Value], cancellationToken)
            .ConfigureAwait(false) is not null, "The first instance must accept the second instance’s signature.");
        fixture.Clock.Advance(TimeSpan.FromDays(2));
        bool oldStored = await fixture.Peek(async (transaction, token) =>
            await transaction.FindCookieKeyAsync(old[0].Substring(start, 32), token).ConfigureAwait(false) is not null, cancellationToken).ConfigureAwait(false);
        Check.True(!oldStored, "The previous signing key must expire.");
    }

    [Test]
    private static async Task SessionsEnforceIdleAndAbsoluteExpiry(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        var idle = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromHours(1));
        Check.True(await fixture.Login.FindSessionAsync(idle, cancellationToken).ConfigureAwait(false) is null, "A session must expire at the one-hour idle limit.");

        var active = await fixture.SignIn(enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        string digest = AccessTokens.Digest(active[0].Substring(AccessCookies.SessionName.Length + 33, 64))!;
        DateTimeOffset signedIn = fixture.Clock.GetUtcNow();
        foreach (var (seconds, written) in new[] { (59, 0), (1, 60) })
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(seconds));
            await fixture.Login.FindSessionAsync(active, cancellationToken).ConfigureAwait(false);
            DateTimeOffset used = await fixture.Peek(async (transaction, token) =>
                (await transaction.FindSessionAsync(digest, forUpdate: false, token).ConfigureAwait(false))!.Used, cancellationToken).ConfigureAwait(false);
            Check.Equal(signedIn.AddSeconds(written), used);
        }

        fixture.Clock.Advance(TimeSpan.FromMinutes(-1));
        for (int index = 0; index < 47; index++)
        {
            fixture.Clock.Advance(TimeSpan.FromMinutes(30));
            Check.True(await fixture.Login.FindSessionAsync(active, cancellationToken).ConfigureAwait(false) is not null, "Recent activity must keep the session alive before the hard limit.");
        }

        fixture.Clock.Advance(TimeSpan.FromMinutes(30));
        Check.True(await fixture.Login.FindSessionAsync(active, cancellationToken).ConfigureAwait(false) is null, "A session must expire at the 24-hour limit.");
    }

    [Test]
    private static async Task RotationAndSignOutRevokeAlreadyIssuedSessionLeases(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        var first = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        var firstLease = (await fixture.Login.FindSessionAsync(first, cancellationToken).ConfigureAwait(false))!;
        var pending = await fixture.Start(cancellationToken).ConfigureAwait(false);
        var replaced = await fixture.NewLogin().CompleteSignInAsync([.. first, .. pending],
            enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, replaced.Status);
        Check.True(first[0] != AccessCookies.SessionName + "=" + replaced.Value, "Sign-in must replace the previous cookie.");
        Check.True(firstLease.Revoked.IsCancellationRequested, "Rotation must cancel the previous session lease.");

        var secondLease = (await fixture.Login.FindSessionAsync([AccessCookies.SessionName + "=" + replaced.Value], cancellationToken)
            .ConfigureAwait(false))!;
        Check.True(await fixture.NewLogin().SignOutAsync(secondLease, cancellationToken).ConfigureAwait(false), "Sign-out must remove the current session.");
        Check.True(secondLease.Revoked.IsCancellationRequested, "Sign-out must signal work that already holds a lease.");
        Check.True(!await fixture.Login.IsSessionActiveAsync(secondLease, cancellationToken).ConfigureAwait(false), "A signed-out session must fail revalidation.");

        var third = await fixture.SignIn(enrolled.RecoveryCodes[2], cancellationToken).ConfigureAwait(false);
        var fourth = await fixture.SignIn(enrolled.RecoveryCodes[3], cancellationToken).ConfigureAwait(false);
        var thirdLease = (await fixture.Login.FindSessionAsync(third, cancellationToken).ConfigureAwait(false))!;
        var fourthLease = (await fixture.Login.FindSessionAsync(fourth, cancellationToken).ConfigureAwait(false))!;
        Check.True(await fixture.NewLogin().SignOutEverywhereAsync(thirdLease, cancellationToken).ConfigureAwait(false), "Account-wide sign-out must succeed.");
        Check.True(thirdLease.Revoked.IsCancellationRequested && fourthLease.Revoked.IsCancellationRequested, "Account-wide sign-out must cancel both leases.");
    }

    [Test]
    private static async Task ResetIssuanceAndRedemptionAreAtomic(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        var active = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        var lease = (await fixture.Login.FindSessionAsync(active, cancellationToken).ConfigureAwait(false))!;
        var challenge = await fixture.Start(cancellationToken).ConfigureAwait(false);
        var issued = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
            await fixture.NewLogin().IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false),
            cancellationToken))).ConfigureAwait(false);
        string[] codes = [.. issued.OfType<string>()];
        Check.Equal(3, codes.Length);
        string newPassword = "another password";
        var finishes = await Task.WhenAll(codes.Select(code =>
            fixture.NewLogin().FinishResetAsync(code, newPassword, cancellationToken).AsTask())).ConfigureAwait(false);
        Check.Equal(1, finishes.Count(status => status == AccessStatus.Accepted));
        Check.True(lease.Revoked.IsCancellationRequested, "Password reset must revoke the previously active lease.");
        foreach (string code in codes)
            Check.Equal(AccessStatus.Rejected, await fixture.Login.FinishResetAsync(code, newPassword, cancellationToken).ConfigureAwait(false));

        Check.True(await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false) is null, "Consuming a reset code must not reopen the rate window.");
        var stale = await fixture.Login.CompleteSignInAsync(challenge, enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Rejected, stale.Status);
        var fresh = await fixture.Start(cancellationToken, newPassword).ConfigureAwait(false);
        var recovery = await fixture.Login.CompleteSignInAsync(fresh, enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, recovery.Status);

        const string invited = "invited@example.com";
        await fixture.Login.InviteAsync(invited, [], TimeSpan.FromHours(1), cancellationToken).ConfigureAwait(false);
        const string joining = "joining@example.com";
        string accepted = (await fixture.Login.InviteAsync(joining, ["Manager"], TimeSpan.FromHours(1), cancellationToken).ConfigureAwait(false))!.Code!;
        Check.True(await fixture.Login.AcceptInvitationAsync(accepted, newPassword, "Manager", cancellationToken).ConfigureAwait(false) is not null, "accepted");
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        (string Name, string Account, bool Code)[] asked =
        [
            ("a known person", LoginFixture.Account, true), ("a stranger", "nobody@example.com", false),
            ("a stranger again", "nobody@example.com", false), ("an invited person", invited, false),
            ("a person who accepted and never signed in", joining, false),
            ("a known person, second", LoginFixture.Account, true), ("a known person, third", LoginFixture.Account, true),
            ("a known person after three codes", LoginFixture.Account, false)
        ];
        foreach (var (name, account, code) in asked)
        {
            var counting = new CountingStore(fixture.Store);
            string? given = await fixture.NewLogin(counting).IssueResetCodeAsync(account, cancellationToken).ConfigureAwait(false);
            Check.Equal(code, given is not null, name);
            Check.Equal("transactions 1, reads 3, writes 1", counting.ToString(), name + " costs the same database work as everybody");
        }

        foreach (var (name, account, known) in new[] { ("a sign-up of a stranger", "new@example.com", false), ("a sign-up of a known person", LoginFixture.Account, true), ("a sign-up of a person who may still repeat the invitation", joining, true) })
        {
            var counting = new CountingStore(fixture.Store);
            Invitation? given = await fixture.NewLogin(counting).SignUpAsync(account, TimeSpan.FromHours(1), cancellationToken).ConfigureAwait(false);
            Check.Equal(known, given is { Known: true, Code: null }, name);
            Check.True(counting.ToString().EndsWith("writes 3", StringComparison.Ordinal), name + " costs the same writes as everybody: " + counting);
        }
    }

    [Test]
    private static async Task ResetWindowExpiresAndPasswordChangeKeepsTheCurrentSession(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string expired = (await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false))!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        Check.Equal(AccessStatus.Rejected,
            await fixture.Login.FinishResetAsync(expired, "new password", cancellationToken).ConfigureAwait(false));
        string pendingReset = (await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false))!;
        var first = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        var second = await fixture.SignIn(enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        var current = (await fixture.Login.FindSessionAsync(first, cancellationToken).ConfigureAwait(false))!;
        var other = (await fixture.Login.FindSessionAsync(second, cancellationToken).ConfigureAwait(false))!;
        var change = await fixture.Login.ChangePasswordAsync(
            current, LoginFixture.Password, "new password", LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, change.Status);
        Check.True(!current.Revoked.IsCancellationRequested && other.Revoked.IsCancellationRequested, "Password change must revoke only the other session.");
        Check.Equal(AccessStatus.Rejected, await fixture.Login.FinishResetAsync(pendingReset, "new password", cancellationToken).ConfigureAwait(false));
    }

    [Test]
    private static async Task InterruptedPasswordTriesStayCounted(CancellationToken cancellationToken)
    {
        (string Name, int Earlier, bool SameNetwork, bool Cancelled)[] cases =
        [
            ("cancelled, network limit", 4, true, true), ("cancelled, account limit", 49, false, true),
            ("storage failure, network limit", 4, true, false), ("storage failure, account limit", 49, false, false)
        ];
        foreach (var (name, earlier, sameNetwork, cancelled) in cases)
        {
            using var fixture = new LoginFixture();
            await fixture.Enroll(cancellationToken).ConfigureAwait(false);
            for (int index = 0; index < earlier; index++)
                await fixture.TryPassword("incorrect", sameNetwork ? "192.0.2.1" : $"198.51.100.{index}", cancellationToken).ConfigureAwait(false);

            using var request = new CancellationTokenSource();
            var store = new InterruptingStore(fixture.Store, 2, cancelled ? request.Cancel : () => throw new IOException("Storage failed."));
            bool interrupted = false;
            try
            {
                await fixture.TryPassword("incorrect", "192.0.2.1", request.Token, login: fixture.NewLogin(store)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                interrupted = true;
            }

            Check.True(interrupted || !cancelled, name + ": the try must be interrupted.");
            var blocked = await fixture.TryPassword(LoginFixture.Password, "192.0.2.1", cancellationToken).ConfigureAwait(false);
            Check.Equal(sameNetwork ? AccessStatus.SlowDown : AccessStatus.PuzzleRequired, blocked.Status, name + ": the try must be counted.");
            Check.Equal(TimeSpan.FromSeconds(sameNetwork ? 2 : 0), blocked.RetryAfter);
            fixture.Clock.Advance(blocked.RetryAfter);
            SignInExtras extras = sameNetwork ? new() : await fixture.Solved(cancellationToken).ConfigureAwait(false);
            var owner = await fixture.TryPassword(LoginFixture.Password, "192.0.2.1", extras, cancellationToken).ConfigureAwait(false);
            Check.True(owner.Status == AccessStatus.Accepted, name + ": the owner must get in after the wait.");
        }
    }

    [Test]
    private static async Task PasswordChangeGuessesAreSlowed(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        var cookie = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        var session = (await fixture.Login.FindSessionAsync(cookie, cancellationToken).ConfigureAwait(false))!;
        var guesses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Login.ChangePasswordAsync(
            session, "incorrect", "new password", LoginFixture.Network, cancellationToken).AsTask())).ConfigureAwait(false);
        Check.Equal(5, guesses.Count(guess => guess.Status == AccessStatus.Rejected));
        Check.Equal(15, guesses.Count(guess => guess.Status == AccessStatus.SlowDown));
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        var change = await fixture.Login.ChangePasswordAsync(
            session, LoginFixture.Password, "new password", LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, change.Status);
        await fixture.Start(cancellationToken, "new password").ConfigureAwait(false);

        foreach (string password in new[] { "incorrect", "new password" })
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(2));
            guesses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Login.StartPhoneEnrollmentAsync(
                session, password, "incorrect", IPAddress.Parse(password == "incorrect" ? "198.51.100.1" : "198.51.100.2"),
                cancellationToken).AsTask())).ConfigureAwait(false);
            Check.Equal(5, guesses.Count(guess => guess.Status == AccessStatus.Rejected));
            Check.Equal(15, guesses.Count(guess => guess.Status == AccessStatus.SlowDown));
        }
    }

    [Test]
    private static async Task BlockedTriesDoNotOccupyThePasswordQueue(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        for (int index = 0; index < 5; index++)
            await fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken, "blocked@example.com").ConfigureAwait(false);

        var working = Enumerable.Range(0, 4).Select(index =>
            fixture.TryPassword("incorrect", "198.51.100.2", cancellationToken, $"other{index}@example.com").AsTask()).ToArray();
        var blocked = Enumerable.Range(0, 300).Select(_ =>
            fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken, "blocked@example.com").AsTask()).ToArray();
        var owner = await fixture.TryPassword(LoginFixture.Password, "192.0.2.1", cancellationToken).ConfigureAwait(false);
        var results = await Task.WhenAll(blocked).ConfigureAwait(false);
        await Task.WhenAll(working).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, owner.Status);
        Check.Equal(300, results.Count(result => result.Status == AccessStatus.SlowDown));

        var queue = new PasswordQueue(1);
        PasswordOwner Net(string network) => PasswordOwner.Visitor(IPAddress.Parse(network));
        Check.True(await queue.EnterAsync(Net("203.0.113.1"), cancellationToken).ConfigureAwait(false), "The first try starts at once.");
        Task<bool>[] flood = [.. Enumerable.Range(0, 300).Select(_ => queue.EnterAsync(Net("203.0.113.1"), cancellationToken).AsTask())];
        using var leaves = new CancellationTokenSource();
        Task<bool> left = queue.EnterAsync(Net("203.0.113.3"), leaves.Token).AsTask();
        Task<bool> neighbour = queue.EnterAsync(Net("203.0.113.2"), cancellationToken).AsTask();
        Task<bool> person = queue.EnterAsync(PasswordOwner.Person("a person"), cancellationToken).AsTask();
        Check.True(!neighbour.IsCompleted && !person.IsCompleted, "A full queue of one network still takes others.");
        await leaves.CancelAsync().ConfigureAwait(false);
        Check.True(await left.ContinueWith(static task => task.IsCanceled, cancellationToken, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false), "A visitor who leaves gives the place back.");
        queue.Leave();
        Check.True(await person.ConfigureAwait(false), "A signed-in person comes first.");
        queue.Leave();
        queue.Leave();
        Check.True(await neighbour.ConfigureAwait(false), "Another network waits for one try of the flood, not for all.");
        for (int index = 0; index < 300; index++)
            queue.Leave();

        bool[] served = await Task.WhenAll(flood).ConfigureAwait(false);
        Check.Equal(PasswordQueue.MostWaiting - 2, served.Count(static entered => entered));
    }

    [Test]
    private static async Task ResetRequestsRunInTheBackgroundAndTheFinishClearsTheSlowDown(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        string[] challenge = await fixture.Start(cancellationToken).ConfigureAwait(false);
        for (int index = 0; index < 5; index++)
        {
            await fixture.Login.CompleteSignInAsync(challenge, "incorrect", cancellationToken).ConfigureAwait(false);
            await fixture.TryPassword("incorrect", "192.0.2.1", cancellationToken).ConfigureAwait(false);
            await fixture.TryPassword("incorrect", "198.51.100.1", cancellationToken).ConfigureAwait(false);
        }

        var delivered = new List<(string Account, string Code)>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool failed = false;
        var requests = new PasswordResetRequests(fixture.Login, async (account, code, token) =>
        {
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            if (!failed)
            {
                failed = true;
                throw new FormatException("The mail failed.");
            }

            delivered.Add((account, code));
        });
        await using (requests.ConfigureAwait(false))
        {
            foreach (string account in new[] { "unknown@example.com", LoginFixture.Account, "", LoginFixture.Account.ToUpperInvariant() })
                requests.Request(account);

            Check.Equal(0, delivered.Count);
            release.SetResult();
        }

        Check.Equal(1L, requests.Failures);
        Check.Equal(1, delivered.Count);
        Check.Equal(LoginFixture.Account, delivered[0].Account);
        Check.Equal(AccessStatus.Accepted, await fixture.Login.FinishResetAsync(
            delivered[0].Code, "new password", cancellationToken).ConfigureAwait(false));
        foreach (string network in new[] { "192.0.2.1", "198.51.100.1" })
        {
            var result = await fixture.TryPassword("new password", network, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Accepted, result.Status);
            var guess = await fixture.Login.CompleteSignInAsync([AccessCookies.ChallengeName + "=" + result.Value], "incorrect", cancellationToken).ConfigureAwait(false);
            Check.True(guess.Status == AccessStatus.SlowDown, "A reset code must not give new guesses at the phone code.");
        }
    }

    [Test]
    private static async Task NewRecoveryCodesAndPhonesNeedBothProofsAgain(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
        byte[] secret = Convert.FromHexString(enrolled.PhoneSecret);
        var changes = new List<AccessChangeKind>();
        var login = fixture.NewLogin(change =>
        {
            Check.Equal(LoginFixture.Account, change.Account);
            changes.Add(change.Kind);
            throw new InvalidOperationException("The report failed.");
        });
        var other = await fixture.SignIn(enrolled.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        var cookie = await fixture.SignIn(enrolled.RecoveryCodes[1], cancellationToken).ConfigureAwait(false);
        var session = (await login.FindSessionAsync(cookie, cancellationToken).ConfigureAwait(false))!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        (string Password, string? Code)[] refused =
        [
            ("incorrect", PhoneNow(fixture, secret)), (LoginFixture.Password, null),
            (LoginFixture.Password, "incorrect"), (LoginFixture.Password, enrolled.RecoveryCodes[0])
        ];
        foreach (var (password, code) in refused)
        {
            var renewal = await login.RenewRecoveryCodesAsync(session, password, code, LoginFixture.Network, cancellationToken).ConfigureAwait(false);
            Check.Equal(AccessStatus.Rejected, renewal.Status);
            Check.Equal(0, renewal.Codes.Length);
        }

        Check.Equal(0, changes.Count);
        var started = await login.StartPhoneEnrollmentAsync(session, LoginFixture.Password, enrolled.RecoveryCodes[2], LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, started.Status);
        var renewed = await login.RenewRecoveryCodesAsync(session, LoginFixture.Password, PhoneNow(fixture, secret), LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, renewed.Status);
        Check.Equal(10, renewed.Codes.Length);
        string oldPhoneCode = PhoneNow(fixture, secret);
        string newPhoneCode = PhoneNow(fixture, Convert.FromHexString(started.Value!));
        Check.Equal(AccessStatus.Rejected, await login.ConfirmPhoneEnrollmentAsync(session, oldPhoneCode, cancellationToken).ConfigureAwait(false));
        Check.Equal(AccessStatus.Accepted, await login.ConfirmPhoneEnrollmentAsync(session, newPhoneCode, cancellationToken).ConfigureAwait(false));
        Check.True(await login.FindSessionAsync(other, cancellationToken).ConfigureAwait(false) is null, "A new phone must end the other sessions.");
        Check.True(await login.IsSessionActiveAsync(session, cancellationToken).ConfigureAwait(false), "A new phone must keep the current session.");

        var challenge = await fixture.Start(cancellationToken).ConfigureAwait(false);
        (string Code, AccessStatus Expected)[] cases =
        [
            (enrolled.RecoveryCodes[3], AccessStatus.Rejected), (oldPhoneCode, AccessStatus.Rejected),
            (newPhoneCode, AccessStatus.Rejected), (renewed.Codes[0], AccessStatus.Accepted)
        ];
        foreach (var (code, expected) in cases)
        {
            var result = await login.CompleteSignInAsync(challenge, code, cancellationToken).ConfigureAwait(false);
            Check.Equal(expected, result.Status);
        }

        var unfinished = await fixture.SignIn(renewed.Codes[1], cancellationToken).ConfigureAwait(false);
        var second = (await login.FindSessionAsync(unfinished, cancellationToken).ConfigureAwait(false))!;
        var abandoned = await login.StartPhoneEnrollmentAsync(second, LoginFixture.Password, renewed.Codes[2], LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, abandoned.Status);
        var changed = await login.ChangePasswordAsync(second, LoginFixture.Password, "new password", LoginFixture.Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, changed.Status);
        Check.True(!await login.IsSessionActiveAsync(session, cancellationToken).ConfigureAwait(false), "A new password must end the other sessions.");
        Check.Equal(AccessStatus.Rejected, await login.ConfirmPhoneEnrollmentAsync(
            second, PhoneNow(fixture, Convert.FromHexString(abandoned.Value!)), cancellationToken).ConfigureAwait(false));

        fixture.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Check.Equal(AccessStatus.ProofRequired, (await login.RenewRecoveryCodesAsync(second, "new password", renewed.Codes[3], LoginFixture.Network, cancellationToken).ConfigureAwait(false)).Status);
        Check.Equal(AccessStatus.ProofRequired, (await login.StartPhoneEnrollmentAsync(second, "new password", renewed.Codes[3], LoginFixture.Network, cancellationToken).ConfigureAwait(false)).Status);
        string reset = (await login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false))!;
        Check.Equal(AccessStatus.Accepted, await login.FinishResetAsync(reset, "newer password", cancellationToken).ConfigureAwait(false));
        AccessChangeKind[] expectedChanges =
            [AccessChangeKind.RecoveryCodesRenewed, AccessChangeKind.PhoneReplaced, AccessChangeKind.PasswordChanged, AccessChangeKind.PasswordReset];
        Check.True(changes.SequenceEqual(expectedChanges), "Every change must be reported once, in order.");
        Check.Equal(4L, login.FailedChangeReports);
    }

    [Test]
    private static async Task ClockCorrectionsDoNotLockAnAccount(CancellationToken cancellationToken)
    {
        (string Name, int WrongPasswords, int WrongCodes, TimeSpan Correction, int LongestWait)[] cases =
        [
            ("signed in while ahead", 0, 0, TimeSpan.FromDays(30), 0),
            ("four wrong passwords", 4, 0, TimeSpan.FromDays(30), 0),
            ("second copy five seconds behind", 4, 0, TimeSpan.FromSeconds(5), 0),
            ("five wrong passwords", 5, 0, TimeSpan.FromDays(30), 2),
            ("fourteen wrong passwords", 14, 0, TimeSpan.FromDays(30), 900),
            ("four wrong codes", 0, 4, TimeSpan.FromDays(30), 0),
            ("five wrong codes", 0, 5, TimeSpan.FromDays(30), 2)
        ];
        foreach (var (name, wrongPasswords, wrongCodes, correction, longestWait) in cases)
        {
            using var fixture = new LoginFixture();
            var enrolled = await fixture.Enroll(cancellationToken).ConfigureAwait(false);
            byte[] secret = Convert.FromHexString(enrolled.PhoneSecret);
            await fixture.SignIn(PhoneCodes.Generate(secret, fixture.Clock.GetUtcNow().ToUnixTimeSeconds() / 30 - 1), cancellationToken).ConfigureAwait(false);
            fixture.Clock.Advance(TimeSpan.FromSeconds(45));
            for (int index = 0; index < 3; index++)
                Check.True(await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false) is not null, name + ": a reset code must be issued.");

            for (int index = 0; index < wrongPasswords;)
            {
                var wrong = await fixture.TryPassword("incorrect", "192.0.2.1", cancellationToken).ConfigureAwait(false);
                fixture.Clock.Advance(wrong.RetryAfter);
                if (wrong.Status == AccessStatus.Rejected)
                    index++;
            }

            if (wrongCodes > 0)
            {
                var challenge = await fixture.Start(cancellationToken).ConfigureAwait(false);
                for (int index = 0; index < wrongCodes; index++)
                    await fixture.Login.CompleteSignInAsync(challenge, "incorrect", cancellationToken).ConfigureAwait(false);
            }

            fixture.Clock.Advance(-correction);
            TimeSpan waited = TimeSpan.Zero;
            AccessResult password = await fixture.TryPassword(LoginFixture.Password, "192.0.2.1", cancellationToken).ConfigureAwait(false);
            if (password.Status == AccessStatus.SlowDown)
            {
                waited += password.RetryAfter;
                fixture.Clock.Advance(password.RetryAfter);
                password = await fixture.TryPassword(LoginFixture.Password, "192.0.2.1", cancellationToken).ConfigureAwait(false);
            }

            Check.True(password.Status == AccessStatus.Accepted, name + ": the password must be accepted.");
            string[] pending = [AccessCookies.ChallengeName + "=" + password.Value];
            AccessResult signedIn = await fixture.Login.CompleteSignInAsync(pending, PhoneNow(fixture, secret), cancellationToken).ConfigureAwait(false);
            if (signedIn.Status == AccessStatus.SlowDown)
            {
                waited += signedIn.RetryAfter;
                fixture.Clock.Advance(signedIn.RetryAfter);
                signedIn = await fixture.Login.CompleteSignInAsync(pending, PhoneNow(fixture, secret), cancellationToken).ConfigureAwait(false);
            }

            Check.True(signedIn.Status == AccessStatus.Accepted, name + ": the phone code must be accepted.");
            Check.True(waited <= TimeSpan.FromSeconds(longestWait), name + ": the wait must stay within its limit.");
            if (correction > TimeSpan.FromHours(1))
                Check.True(await fixture.Login.IssueResetCodeAsync(LoginFixture.Account, cancellationToken).ConfigureAwait(false) is not null, name + ": a reset must be possible.");
        }
    }

    private static string PhoneNow(LoginFixture fixture, byte[] secret) =>
        PhoneCodes.Generate(secret, fixture.Clock.GetUtcNow().ToUnixTimeSeconds() / 30);

    private static ValueTask<AccessAccount?> ReadAccount(LoginFixture fixture, CancellationToken cancellationToken) =>
        fixture.Peek((transaction, token) => transaction.FindPersonAsync(LoginFixture.Account, forUpdate: false, token), cancellationToken);
}
