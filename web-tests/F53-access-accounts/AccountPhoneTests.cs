using Agni.TestRunner;
using Agni.Web.Access;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Accounts;

internal static class AccountPhoneTests
{
    private const string NewPassword = "a new long password";

    [Test]
    private static async Task A_lost_answer_or_a_lost_phone_never_locks_a_person_out_or_lets_a_stranger_in(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("phone", cancellationToken).ConfigureAwait(false);
        Visitor visitor = site.Visitor();
        Task<Reply> Post(Visitor who, string path, params (string, object)[] fields) => who.PostAsync(path, Visitor.Json(fields), cancellationToken);
        Task<Reply> Accept(string code, string password) => Post(visitor, "/account/invitation/accept", ("code", code), ("password", password));
        Task<Reply> Finish(string code, string password) => Post(visitor, "/account/phone/restart", ("code", code), ("password", password));
        Task Sql(string statement) => RealSqlite.RunAsync(site.Kit.Database, cancellationToken, statement);
        async Task<Reply> SignIn(string email, string password, string code)
        {
            Reply step = await Post(visitor, "/account/sign-in", ("email", email), ("password", password)).ConfigureAwait(false);
            Check.Equal(200, step.Status, "the password step of " + email + ": " + step);
            return await Post(visitor, "/account/sign-in/code", ("code", code)).ConfigureAwait(false);
        }

        async Task<Reply> Sixth(string path, string code)
        {
            for (int at = 0; at < 5; at++)
            {
                Reply refused = await Post(visitor, path, ("code", code), ("password", "not the password")).ConfigureAwait(false);
                Check.Equal(400, refused.Status, "try " + at + ": " + refused);
            }

            Reply blocked = await Post(visitor, path, ("code", code), ("password", "not the password")).ConfigureAwait(false);
            await Sql("delete from agni_slow_down_counters where counter_key like 'code:%'").ConfigureAwait(false);
            return blocked;
        }

        (int made, string shown, string problem) = await site.Kit.ToolAsync(cancellationToken, "first-account", site.Kit.Main, "--email", ClubSite.BossEmail).ConfigureAwait(false);
        Check.Equal(0, made, problem);
        string first = ClubSite.CodeIn(shown);
        string[] lost = [];
        string[] kept = [];
        await RunAsync(
        [
            ("the first manager accepts, and the answer is lost", async () => { Reply reply = await Accept(first, ClubSite.Password).ConfigureAwait(false); lost = reply.Texts("recovery_codes"); return reply; }, 200, "phone_secret"),
            ("another password is refused like a wrong code", () => Accept(first, NewPassword), 400, "code-refused"),
            ("the same password gives new secrets", async () =>
            {
                Reply reply = await Accept(first, ClubSite.Password).ConfigureAwait(false);
                kept = reply.Texts("recovery_codes");
                Check.True(!kept.Intersect(lost).Any(), "fresh recovery codes");
                return reply;
            }, 200, "phone_secret"),
            ("the lost secrets are dead", () => SignIn(ClubSite.BossEmail, ClubSite.Password, lost[0]), 401, "sign-in-refused"),
            ("guessing the password of a right code is slowed", () => Sixth("/account/invitation/accept", first), 429, "too-many"),
            ("and so is a made-up code", () => Sixth("/account/invitation/accept", new string('A', 64)), 429, "too-many"),
            ("two at the same moment leave one set of secrets", async () =>
            {
                Reply[] both = await Task.WhenAll(Accept(first, ClubSite.Password), Accept(first, ClubSite.Password)).ConfigureAwait(false);
                Check.True(both.All(static reply => reply.Status == 200), both[0] + " " + both[1]);
                int valid = 0;
                foreach (Reply reply in both)
                {
                    string[] codes = reply.Texts("recovery_codes");
                    string hashes = string.Join(", ", codes.Select(static code => "'" + AccessTokens.Digest(code) + "'"));
                    long stored = await site.CountAsync("select count(*) from agni_recovery_codes where code_hash in (" + hashes + ")", cancellationToken).ConfigureAwait(false);
                    valid += stored == 10 ? 1 : 0;
                    kept = stored == 10 ? codes : kept;
                }

                Check.Equal(1, valid, "valid sets");
                Check.Equal(10L, await site.CountAsync("select count(*) from agni_recovery_codes", cancellationToken).ConfigureAwait(false), "stored codes");
                return both[0];
            }, 200, "phone_secret"),
            ("the first complete sign-in works", () => SignIn(ClubSite.BossEmail, ClubSite.Password, kept[0]), 200, "done"),
            ("after it the code is dead", () => Accept(first, ClubSite.Password), 400, "code-refused"),
        ]).ConfigureAwait(false);

        var boss = new Person(ClubSite.BossEmail, visitor, new Queue<string>(kept.Skip(1)));
        visitor = site.Visitor();
        Person staff = await site.InvitedAsync(boss, "staff@example.com", "Staff", cancellationToken).ConfigureAwait(false);
        await Post(boss.Visitor, "/account/people/invite", ("email", "late@example.com"), ("role", "Staff")).ConfigureAwait(false);
        string late = ClubSite.CodeIn(await site.MessageAsync("late@example.com", "invitation", cancellationToken).ConfigureAwait(false));
        Task<long> Number(string email) => site.CountAsync("select person_number from agni_people where account_name = '" + email + "'", cancellationToken);
        long bossNumber = await Number(boss.Email).ConfigureAwait(false);
        long staffNumber = await Number(staff.Email).ConfigureAwait(false);
        long lateNumber = await Number("late@example.com").ConfigureAwait(false);
        Task<Reply> Restart(long person, params (string, object)[] more) => Post(boss.Visitor, "/account/people/restart-phone", [("person", person), .. more]);
        async Task<string> PhoneCode(int skip) => ClubSite.CodeIn(await site.MessageAsync(staff.Email, "phone", cancellationToken, skip).ConfigureAwait(false));
        async Task<Reply> Tool(string action, string email)
        {
            (int exit, string output, string error) = await site.Kit.ToolAsync(cancellationToken, action, site.Kit.Main, "--email", email).ConfigureAwait(false);
            return new Reply(exit, output + error, [], null);
        }

        string code = string.Empty;
        string phone = string.Empty;
        await RunAsync(
        [
            ("a person who accepted and never signed in", () => Accept(late, ClubSite.Password), 200, "phone_secret"),
            ("has no phone to restart", () => Restart(lateNumber), 404, "no-person"),
            ("an ended code no longer repeats", async () => { await Sql("update agni_reset_codes set issued_at = 0, expires_at = 1 where person_number = " + lateNumber).ConfigureAwait(false); return await Accept(late, ClubSite.Password).ConfigureAwait(false); }, 400, "code-refused"),
            ("a new invitation takes a new password", async () =>
            {
                await Post(boss.Visitor, "/account/people/invite", ("email", "late@example.com")).ConfigureAwait(false);
                late = ClubSite.CodeIn(await site.MessageAsync("late@example.com", "invitation", cancellationToken, skip: 1).ConfigureAwait(false));
                return await Accept(late, NewPassword).ConfigureAwait(false);
            }, 200, "phone_secret"),
            ("staff may not restart a phone", () => Post(staff.Visitor, "/account/people/restart-phone", ("person", bossNumber)), 403, "not-allowed"),
            ("a manager may not restart their own", () => Restart(bossNumber), 409, "own-account"),
            ("an unknown person", () => Restart(999_999), 404, "no-person"),
            ("a closed person", async () =>
            {
                await Post(boss.Visitor, "/account/people/close", ("person", lateNumber)).ConfigureAwait(false);
                return await Restart(lateNumber).ConfigureAwait(false);
            }, 404, "no-person"),
            ("a wrong confirmation is named", () => Restart(staffNumber, ("person_checked", "no")), 400, "person_checked"),
            ("a restart ends the running requests and shows no code", async () =>
            {
                Task<Reply> slow = staff.Visitor.GetAsync("/slow", cancellationToken);
                await Task.Delay(700, cancellationToken).ConfigureAwait(false);
                Reply restarted = await Restart(staffNumber).ConfigureAwait(false);
                Reply ended = await slow.ConfigureAwait(false);
                Check.Equal(401, ended.Status, "the running request: " + ended);
                Check.Equal(string.Empty, restarted.Body, "the answer is empty");
                code = await PhoneCode(0).ConfigureAwait(false);
                return restarted;
            }, 204, string.Empty),
            ("the person is warned", async () => new Reply(200, await site.MessageAsync(staff.Email, "warning", cancellationToken).ConfigureAwait(false), [], null), 200, "was restarted"),
            ("the old session is dead", () => staff.Visitor.GetAsync("/whoami", cancellationToken), 401, "no-login"),
            ("the old recovery codes are dead", () => SignIn(staff.Email, ClubSite.Password, staff.Codes.Peek()), 401, "sign-in-refused"),
            ("guessing the password is slowed", () => Sixth("/account/phone/restart", code), 429, "too-many"),
            ("the code with a wrong password is refused", () => Finish(code, NewPassword), 400, "code-refused"),
            ("the code is no reset code", () => Post(visitor, "/account/reset/finish", ("code", code), ("password", NewPassword)), 400, "code-refused"),
            ("and no invitation", () => Accept(code, ClubSite.Password), 400, "code-refused"),
            ("the mailbox alone sets a password", async () =>
            {
                await Post(visitor, "/account/reset/start", ("email", staff.Email)).ConfigureAwait(false);
                string reset = ClubSite.CodeIn(await site.MessageAsync(staff.Email, "reset", cancellationToken).ConfigureAwait(false));
                return await Post(visitor, "/account/reset/finish", ("code", reset), ("password", NewPassword)).ConfigureAwait(false);
            }, 204, string.Empty),
            ("but that kills the phone code", () => Finish(code, NewPassword), 400, "code-refused"),
            ("and the manager is told before a second restart", () => Restart(staffNumber), 409, "password-by-mail"),
            ("after speaking with the person the manager restarts", () => Restart(staffNumber, ("person_checked", "yes")), 204, string.Empty),
            ("code and password give new secrets", async () =>
            {
                code = await PhoneCode(1).ConfigureAwait(false);
                Reply reply = await Finish(code, NewPassword).ConfigureAwait(false);
                phone = reply.Field("phone_secret");
                return reply;
            }, 200, "recovery_codes"),
            ("the code works once", () => Finish(code, NewPassword), 400, "code-refused"),
            ("the first phone code signs in", () => SignIn(staff.Email, NewPassword, PhoneCodes.Generate(AccountFlowTests.FromPhone(phone), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30)), 200, "done"),
            ("the record names the manager who did it", async () => new Reply((int)await site.CountAsync("select count(*) from agni_person_roles where person_number = " + staffNumber + " and role_name = '#phone-restart-by-" + bossNumber + "' and assigned_at > 0", cancellationToken).ConfigureAwait(false), string.Empty, [], null), 1, string.Empty),
            ("no other mark is left", async () => new Reply((int)await site.CountAsync("select count(*) from agni_person_roles where person_number = " + staffNumber + " and role_name like '#%'", cancellationToken).ConfigureAwait(false), string.Empty, [], null), 1, string.Empty),
            ("the marks are no roles", async () =>
            {
                Reply people = await boss.Visitor.GetAsync("/account/people", cancellationToken).ConfigureAwait(false);
                Check.True(!people.Body.Contains('#', StringComparison.Ordinal), people.ToString());
                return people;
            }, 200, "staff@example.com"),
            ("a third restart", () => Restart(staffNumber), 204, string.Empty),
            ("a fourth within ten minutes is too many", () => Restart(staffNumber), 429, "too-many"),
            ("the tool is not for other people", () => Tool("restart-phone", staff.Email), 1, "not a manager"),
            ("a manager without a phone frees nobody", async () =>
            {
                await Post(boss.Visitor, "/account/people/give-role", ("person", staffNumber), ("role", "Manager")).ConfigureAwait(false);
                return await Post(boss.Visitor, "/account/people/take-role", ("person", bossNumber), ("role", "Manager")).ConfigureAwait(false);
            }, 409, "last-manager"),
            ("two managers who restart each other at the same moment never both succeed", async () =>
            {
                Person second = await site.InvitedAsync(boss, "second@example.com", "Manager", cancellationToken).ConfigureAwait(false);
                long secondNumber = await Number(second.Email).ConfigureAwait(false);
                await Sql("create table kept_people as select * from agni_people").ConfigureAwait(false);
                await Sql("create table kept_sessions as select * from agni_sessions").ConfigureAwait(false);
                Reply last = new(0, string.Empty, [], null);
                for (int at = 0; at < 60; at++)
                {
                    Reply[] both = await Task.WhenAll(Restart(secondNumber), Post(second.Visitor, "/account/people/restart-phone", ("person", bossNumber))).ConfigureAwait(false);
                    Check.Equal(1, both.Count(static reply => reply.Status == 204), "round " + at + ": " + both[0] + " " + both[1]);
                    last = both.First(static reply => reply.Status != 204);
                    await Sql("delete from agni_sessions").ConfigureAwait(false);
                    await Sql("insert into agni_sessions select * from kept_sessions").ConfigureAwait(false);
                    await Sql("delete from agni_slow_down_counters where counter_key like 'phone-restart:%'").ConfigureAwait(false);
                    await Sql("update agni_people set (sealed_phone, credential_version, challenge_version) = (select k.sealed_phone, k.credential_version, k.challenge_version from kept_people k where k.person_number = agni_people.person_number)").ConfigureAwait(false);
                }

                await Post(boss.Visitor, "/account/people/close", ("person", secondNumber)).ConfigureAwait(false);
                return last;
            }, 401, "no-login"),
            ("the tool is refused while another manager can sign in", () => Tool("restart-phone", staff.Email), 1, "Another manager"),
            ("the tool helps the last manager", async () => { Reply shownCode = await Tool("restart-phone", boss.Email).ConfigureAwait(false); code = ClubSite.CodeIn(shownCode.Body); return shownCode; }, 0, "within 30 minutes"),
            ("even then no first manager can be made", () => Tool("first-account", "other@example.com"), 1, "A manager already exists"),
            ("the session of the last manager is dead", () => boss.Visitor.GetAsync("/whoami", cancellationToken), 401, "no-login"),
            ("the code of the server needs the password too", () => Finish(code, NewPassword), 400, "code-refused"),
            ("with it the last manager has new secrets", async () => { Reply reply = await Finish(code, ClubSite.Password).ConfigureAwait(false); kept = reply.Texts("recovery_codes"); return reply; }, 200, "phone_secret"),
            ("and signs in", () => SignIn(boss.Email, ClubSite.Password, kept[0]), 200, "done"),
        ]).ConfigureAwait(false);
        Check.True(!site.Kit.LogText.Contains(code, StringComparison.Ordinal), "no code is in the log");
    }

    private static async Task RunAsync((string Name, Func<Task<Reply>> Ask, int Status, string Holds)[] rows)
    {
        foreach ((string name, Func<Task<Reply>> ask, int status, string holds) in rows)
        {
            Reply reply = await ask().ConfigureAwait(false);
            Check.Equal(status, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
        }
    }
}
