using Agni.TestRunner;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Accounts;

internal static class AccountFlowTests
{
    [Test]
    private static async Task A_signed_in_person_is_the_same_one_value_everywhere(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("flow", cancellationToken, AccountsKit.Sample("club") + "\nstatic \"members\" at \"/members\" access signed_in\n\nstatic \"plans\" at \"/plans\" access Staff\n").ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person member = await site.InvitedAsync(boss, "member@example.com", "Member", cancellationToken).ConfigureAwait(false);
        Visitor nobody = site.Visitor();
        long bossNumber = await site.CountAsync("select person_number from agni_people where account_name = 'boss@example.com'", cancellationToken).ConfigureAwait(false);
        long memberNumber = await site.CountAsync("select person_number from agni_people where account_name = 'member@example.com'", cancellationToken).ConfigureAwait(false);
        (string Name, Func<Task<Reply>> Ask, int Status, string Holds)[] rows =
        [
            ("nobody signed in is 401, never a redirect", () => nobody.GetAsync("/whoami", cancellationToken), 401, "no-login"),
            ("an open route needs nobody", () => nobody.GetAsync("/open", cancellationToken), 200, "open"),
            ("the function gets the person as User", () => member.Visitor.GetAsync("/whoami", cancellationToken), 200, memberNumber + " member@example.com staff=false manager=false"),
            ("a manager has the role in user.has", () => boss.Visitor.GetAsync("/whoami", cancellationToken), 200, bossNumber + " boss@example.com staff=false manager=true"),
            ("my account gives the same number", () => member.Visitor.GetAsync("/account/me", cancellationToken), 200, "\"id\":" + memberNumber),
            ("a wrong role is 403", () => member.Visitor.GetAsync("/staff", cancellationToken), 403, "not-allowed"),
            ("a note is written for the person asking", () => member.Visitor.PostAsync("/notes", Visitor.Json(("text", "mine")), cancellationToken), 200, "1"),
            ("the person reads their own note", () => member.Visitor.GetAsync("/notes", cancellationToken), 200, "mine"),
            ("another person does not see it", () => boss.Visitor.GetAsync("/notes", cancellationToken), 200, "[]"),
            ("the manager page wants fresh proof after five minutes only", () => boss.Visitor.GetAsync("/manager", cancellationToken), 200, "manager"),
            ("sign-up is open in this program", () => nobody.PostAsync("/account/sign-up", Visitor.Json(("email", "new@example.com")), cancellationToken), 202, "if-new"),
            ("a form works as well as JSON", () => nobody.PostAsync("/account/reset/start", "email=member%40example.com", cancellationToken, "application/x-www-form-urlencoded"), 202, "if-known"),
            ("a manager lists people page by page", () => boss.Visitor.GetAsync("/account/people?after=0", cancellationToken), 200, "member@example.com"),
            ("a member may not list people", () => member.Visitor.GetAsync("/account/people", cancellationToken), 403, "not-allowed"),
            ("a health question needs nobody", () => nobody.GetAsync("/health/live", cancellationToken), 200, "ok"),
            ("an unknown address below /account is nothing", () => member.Visitor.GetAsync("/account/list.txt", cancellationToken), 404, "not-found"),
            ("files for signed-in people are closed to others", () => nobody.GetAsync("/members/list.txt", cancellationToken), 401, "no-login"),
            ("a signed-in person reads them", () => member.Visitor.GetAsync("/members/list.txt", cancellationToken), 200, "members only"),
            ("another site does not read them for the person", () => member.Visitor.GetAsync("/members/list.txt", cancellationToken, site: "cross-site"), 401, "no-login"),
            ("files for a role are closed to other roles", () => member.Visitor.GetAsync("/plans/plan.txt", cancellationToken), 403, "not-allowed"),
            ("a manager gives the role", () => boss.Visitor.PostAsync("/account/people/give-role", Visitor.Json(("person", memberNumber), ("role", "Staff")), cancellationToken), 204, string.Empty),
            ("then the files of the role are open", () => member.Visitor.GetAsync("/plans/plan.txt", cancellationToken), 200, "staff only"),
            ("signing out ends the session", () => member.Visitor.PostAsync("/account/sign-out", "{}", cancellationToken), 204, string.Empty),
            ("and closes the files", () => member.Visitor.GetAsync("/members/list.txt", cancellationToken), 401, "no-login"),
            ("the old cookie no longer works", () => member.Visitor.GetAsync("/whoami", cancellationToken), 401, "no-login"),
            ("a database that fails is 503, try again", async () =>
            {
                await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, "alter table agni_sessions rename to sessions_away").ConfigureAwait(false);
                Reply failed = await boss.Visitor.GetAsync("/whoami", cancellationToken).ConfigureAwait(false);
                await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, "alter table sessions_away rename to agni_sessions").ConfigureAwait(false);
                return failed;
            }, 503, "busy"),
            ("the session is still there afterwards", () => boss.Visitor.GetAsync("/whoami", cancellationToken), 200, "manager=true"),
            ("signing out works with no body at all", () => boss.Visitor.PostAsync("/account/sign-out", new ByteArrayContent([]), cancellationToken), 204, string.Empty),
        ];
        string? oldSession = null;
        foreach ((string name, Func<Task<Reply>> ask, int status, string holds) in rows)
        {
            oldSession ??= member.Visitor.Session;
            Reply reply = await ask().ConfigureAwait(false);
            Check.Equal(status, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
            Check.True(reply.Location is null, name + ": no redirect");
            Check.True(reply.Cache.Contains("no-store", StringComparison.Ordinal) || (reply.Body.EndsWith(" only", StringComparison.Ordinal) && reply.Cache.Contains("private", StringComparison.Ordinal)), name + ": kept out of shared caches: " + reply.Cache);
        }

        member.Visitor.Session = oldSession;
        Check.Equal(401, (await member.Visitor.GetAsync("/whoami", cancellationToken).ConfigureAwait(false)).Status, "a signed-out session number stays dead");
        Check.Equal(1L, await site.CountAsync("select count(*) from agni_changes where changed_by = '" + memberNumber + "'", cancellationToken).ConfigureAwait(false),
            "the record of changes names the person who wrote the note");
        string welcome = await site.MessageAsync("new@example.com", "invitation", cancellationToken).ConfigureAwait(false);
        Person newcomer = await site.AcceptAsync("new@example.com", ClubSite.CodeIn(welcome), cancellationToken).ConfigureAwait(false);
        Check.True((await newcomer.Visitor.GetAsync("/whoami", cancellationToken).ConfigureAwait(false)).Body.Contains("new@example.com", StringComparison.Ordinal), "an open sign-up makes an account");
        Check.True(newcomer.PhoneSecret.Length == 32 && newcomer.PhoneSecret.All(static letter => PhoneLetters.Contains(letter, StringComparison.Ordinal)), "an authenticator app takes the secret: Base32");
        newcomer.Codes.Clear();
        newcomer.Codes.Enqueue(Agni.Web.Access.PhoneCodes.Generate(FromPhone(newcomer.PhoneSecret), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30));
        Reply byPhone = await ClubSite.SignInAsync(newcomer, cancellationToken).ConfigureAwait(false);
        Check.Equal(200, byPhone.Status, "the number of an authenticator app signs in: " + byPhone);
    }

    private const string PhoneLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    internal static byte[] FromPhone(string secret)
    {
        var number = System.Numerics.BigInteger.Zero;
        foreach (char letter in secret)
        {
            number = number * 32 + PhoneLetters.IndexOf(letter, StringComparison.Ordinal);
        }

        byte[] bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
        return [.. new byte[20 - bytes.Length], .. bytes];
    }
}
