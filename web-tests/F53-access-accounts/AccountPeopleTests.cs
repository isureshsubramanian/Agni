using Agni.TestRunner;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Accounts;

internal static class AccountPeopleTests
{
    [Test]
    private static async Task Managers_change_people_and_the_change_works_from_the_next_request(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("people", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person staff = await site.InvitedAsync(boss, "staff@example.com", "Staff", cancellationToken).ConfigureAwait(false);
        long bossNumber = await site.CountAsync("select person_number from agni_people where account_name = 'boss@example.com'", cancellationToken).ConfigureAwait(false);
        long staffNumber = await site.CountAsync("select person_number from agni_people where account_name = 'staff@example.com'", cancellationToken).ConfigureAwait(false);
        string Staff(string role) => Visitor.Json(("person", staffNumber), ("role", role));
        string Boss(string role) => Visitor.Json(("person", bossNumber), ("role", role));
        Task<Reply> Post(Person who, string path, string body) => who.Visitor.PostAsync(path, body, cancellationToken);
        Task<Reply> Get(Person who, string path) => who.Visitor.GetAsync(path, cancellationToken);
        Task Sql(string statement) => RealSqlite.RunAsync(site.Kit.Database, cancellationToken, statement);
        Visitor stranger = site.Visitor();
        Task<Reply> SignUp(string email) => stranger.PostAsync("/account/sign-up", Visitor.Json(("email", email)), cancellationToken);
        async Task Settled(string name)
        {
            await SignUp(name + "-marker@example.com").ConfigureAwait(false);
            await site.MessageAsync(name + "-marker@example.com", "invitation", cancellationToken).ConfigureAwait(false);
        }

        (string Name, Func<Task<Reply>> Ask, int Status, string Holds)[] rows =
        [
            ("an invited role works", () => Get(staff, "/staff"), 200, "staff"),
            ("staff are no manager", () => Post(staff, "/account/people/give-role", Staff("Manager")), 403, "not-allowed"),
            ("a manager takes a role away", () => Post(boss, "/account/people/take-role", Staff("Staff")), 204, string.Empty),
            ("the next request has no role", () => Get(staff, "/staff"), 403, "not-allowed"),
            ("a manager gives it back", () => Post(boss, "/account/people/give-role", Staff("Staff")), 204, string.Empty),
            ("the next request has it again", () => Get(staff, "/staff"), 200, "staff"),
            ("a role the program does not have is refused", () => Post(boss, "/account/people/give-role", Staff("Owner")), 400, "is not a role of this program"),
            ("an unknown person is 404", () => Post(boss, "/account/people/give-role", Visitor.Json(("person", 999_999), ("role", "Staff"))), 404, "no-person"),
            ("the last manager keeps the role", () => Post(boss, "/account/people/take-role", Boss("Manager")), 409, "last-manager"),
            ("the last manager cannot be closed", () => Post(boss, "/account/people/close", Visitor.Json(("person", bossNumber))), 409, "last-manager"),
            ("a manager closes an account", () => Post(boss, "/account/people/close", Visitor.Json(("person", staffNumber))), 204, string.Empty),
            ("a closed account is signed out at once", () => Get(staff, "/whoami"), 401, "no-login"),
            ("a closed account cannot sign in", () => ClubSite.SignInAsync(staff, cancellationToken), 401, "sign-in-refused"),
            ("the list shows it closed", () => Get(boss, "/account/people"), 200, "\"closed\":true"),
            ("a manager reopens it", () => Post(boss, "/account/people/reopen", Visitor.Json(("person", staffNumber))), 204, string.Empty),
            ("it signs in again", () => ClubSite.SignInAsync(staff, cancellationToken), 200, "done"),
            ("a manager ends its sessions", () => Post(boss, "/account/people/end-sessions", Visitor.Json(("person", staffNumber))), 204, string.Empty),
            ("its session is gone", () => Get(staff, "/whoami"), 401, "no-login"),
            ("a person who is only invited gets the manager role", async () =>
            {
                await Post(boss, "/account/people/invite", Visitor.Json(("email", "later@example.com"))).ConfigureAwait(false);
                await site.MessageAsync("later@example.com", "invitation", cancellationToken).ConfigureAwait(false);
                long later = await site.CountAsync("select person_number from agni_people where account_name = 'later@example.com'", cancellationToken).ConfigureAwait(false);
                return await Post(boss, "/account/people/give-role", Visitor.Json(("person", later), ("role", "Manager"))).ConfigureAwait(false);
            }, 204, string.Empty),
            ("an invited manager does not free the last one", () => Post(boss, "/account/people/take-role", Boss("Manager")), 409, "last-manager"),
            ("and the last one cannot be closed for it", () => Post(boss, "/account/people/close", Visitor.Json(("person", bossNumber))), 409, "last-manager"),
            ("a second manager is made", () => Post(boss, "/account/people/give-role", Staff("Manager")), 204, string.Empty),
            ("then the first may step down", () => Post(boss, "/account/people/take-role", Boss("Manager")), 204, string.Empty),
            ("and is no manager from the next request", () => Get(boss, "/account/people"), 403, "not-allowed"),
            ("the new manager gives it back", async () => { await ClubSite.SignInAsync(staff, cancellationToken).ConfigureAwait(false); return await Post(staff, "/account/people/give-role", Boss("Manager")).ConfigureAwait(false); }, 204, string.Empty),
            ("a stored role the program no longer has gives no right", async () => { await Sql("insert into agni_person_roles (person_number, role_name, assigned_at) values (" + staffNumber + ", 'Owner', 0)").ConfigureAwait(false); return await Get(staff, "/account/me").ConfigureAwait(false); }, 200, "\"roles\":[\"Manager\",\"Staff\"]"),
            ("a session from after now is no fresh proof", async () => { await Sql("update agni_sessions set started_at = started_at + 3600000").ConfigureAwait(false); Reply ahead = await Get(boss, "/manager").ConfigureAwait(false); await Sql("update agni_sessions set started_at = started_at - 3600000").ConfigureAwait(false); return ahead; }, 403, "needs-fresh-proof"),
            ("an old session needs fresh proof for manager work", async () => { await Sql("update agni_sessions set started_at = started_at - 600000").ConfigureAwait(false); return await Get(boss, "/account/people").ConfigureAwait(false); }, 403, "needs-fresh-proof"),
            ("and for a route with needs fresh", () => Get(boss, "/manager"), 403, "needs-fresh-proof"),
            ("a wrong password does not prove again", () => Post(boss, "/account/prove-again", Visitor.Json(("password", "not the password"), ("code", boss.Codes.Peek()))), 403, "refused"),
            ("proving again gives a fresh session", () => Post(boss, "/account/prove-again", Visitor.Json(("password", ClubSite.Password), ("code", boss.Codes.Dequeue()))), 204, string.Empty),
            ("then the route works", () => Get(boss, "/manager"), 200, "manager"),
            ("a manager reads people page by page", () => Get(boss, "/account/people?after=" + bossNumber), 200, "staff@example.com"),
            ("the page after the last person is empty", () => Get(boss, "/account/people?after=999999"), 200, "{\"people\":[],\"next\":null}"),
            ("a wrong page number is refused", () => Get(boss, "/account/people?after=x"), 400, "after"),
            ("an invited manager who never came is no second manager", async () =>
            {
                await Post(boss, "/account/people/take-role", Staff("Manager")).ConfigureAwait(false);
                await Post(boss, "/account/people/invite", Visitor.Json(("email", "ghost@example.com"), ("role", "Manager"))).ConfigureAwait(false);
                await site.MessageAsync("ghost@example.com", "invitation", cancellationToken).ConfigureAwait(false);
                return await Post(boss, "/account/people/take-role", Boss("Manager")).ConfigureAwait(false);
            }, 409, "last-manager"),
            ("nor may the only real manager be closed", () => Post(boss, "/account/people/close", Visitor.Json(("person", bossNumber))), 409, "last-manager"),
            ("the role of an ended invitation is gone at a later sign-up", async () =>
            {
                await Sql("update agni_reset_codes set issued_at = 0, expires_at = 1").ConfigureAwait(false);
                await Post(boss, "/account/sign-up", Visitor.Json(("email", "ghost@example.com"))).ConfigureAwait(false);
                string message = await site.MessageAsync("ghost@example.com", "invitation", cancellationToken, skip: 1).ConfigureAwait(false);
                return await Get(await site.AcceptAsync("ghost@example.com", ClubSite.CodeIn(message), cancellationToken).ConfigureAwait(false), "/account/me").ConfigureAwait(false);
            }, 200, "\"roles\":[]"),
            ("a flood of sign-ups does not stop the invitation of a manager", async () =>
            {
                for (int at = 0; at < 4; at++)
                {
                    await SignUp("flooded@example.com").ConfigureAwait(false);
                }

                await Settled("first").ConfigureAwait(false);
                Check.Equal(3, (await site.BodiesAsync("flooded@example.com", "invitation", cancellationToken).ConfigureAwait(false)).Length, "strangers send three messages at most");
                for (int at = 0; at < 4; at++)
                {
                    await Post(boss, "/account/people/invite", Visitor.Json(("email", "flooded@example.com"), ("role", "Staff"))).ConfigureAwait(false);
                }

                string message = await site.MessageAsync("flooded@example.com", "invitation", cancellationToken, skip: 5).ConfigureAwait(false);
                await Post(boss, "/account/people/invite", Visitor.Json(("email", "second-marker@example.com"))).ConfigureAwait(false);
                await site.MessageAsync("second-marker@example.com", "invitation", cancellationToken).ConfigureAwait(false);
                Check.Equal(6, (await site.BodiesAsync("flooded@example.com", "invitation", cancellationToken).ConfigureAwait(false)).Length, "managers too");
                return await Get(await site.AcceptAsync("flooded@example.com", ClubSite.CodeIn(message), cancellationToken).ConfigureAwait(false), "/account/me").ConfigureAwait(false);
            }, 200, "\"roles\":[\"Staff\"]"),
            ("a sign-up by a stranger takes no role from a person who accepted", async () =>
            {
                await Post(boss, "/account/people/invite", Visitor.Json(("email", "slow@example.com"), ("role", "Staff"))).ConfigureAwait(false);
                string code = ClubSite.CodeIn(await site.MessageAsync("slow@example.com", "invitation", cancellationToken).ConfigureAwait(false));
                Visitor browser = site.Visitor();
                Reply accepted = await browser.PostAsync("/account/invitation/accept", Visitor.Json(("code", code), ("password", ClubSite.Password)), cancellationToken).ConfigureAwait(false);
                await Sql("update agni_reset_codes set issued_at = 0, expires_at = 1").ConfigureAwait(false);
                await SignUp("slow@example.com").ConfigureAwait(false);
                await Settled("second-stranger").ConfigureAwait(false);
                var slow = new Person("slow@example.com", browser, new Queue<string>(accepted.Texts("recovery_codes")));
                await ClubSite.SignInAsync(slow, cancellationToken).ConfigureAwait(false);
                return await Get(slow, "/account/me").ConfigureAwait(false);
            }, 200, "\"roles\":[\"Staff\"]"),
        ];
        foreach ((string name, Func<Task<Reply>> ask, int status, string holds) in rows)
        {
            Reply reply = await ask().ConfigureAwait(false);
            Check.Equal(status, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
        }
    }
}
