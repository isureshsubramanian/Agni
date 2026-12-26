using System.Diagnostics;
using Agni.TestRunner;
using Agni.Web.Access;

namespace Agni.Web.Tests.Accounts;

internal static class AccountAttackTests
{
    [Test]
    private static async Task Attacks_on_sessions_codes_and_steps_are_refused(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("attacks", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person member = await site.InvitedAsync(boss, "member@example.com", "Member", cancellationToken).ConfigureAwait(false);
        Visitor stranger = site.Visitor();
        var seen = new List<string>();
        string realSession = member.Visitor.Session!;
        string Forged(string session) => session[..^1] + (session[^1] == '0' ? '1' : '0');
        Task<Reply> Json(Visitor visitor, string path, params (string, object)[] fields) => visitor.PostAsync(path, Visitor.Json(fields), cancellationToken);
        string invitation = string.Empty;
        string reset = string.Empty;
        long people = 0;
        (string Name, Func<Task<Reply>> Ask, int Status, string Holds)[] rows =
        [
            ("a session number with one changed letter is nobody", () => { stranger.Session = Forged(realSession); return stranger.GetAsync("/whoami", cancellationToken); }, 401, "no-login"),
            ("a made-up long session number is nobody", () => { stranger.Session = new string('a', 160); return stranger.GetAsync("/whoami", cancellationToken); }, 401, "no-login"),
            ("a made-up short session number is nobody", () => { stranger.Session = new string('b', 64); return stranger.GetAsync("/whoami", cancellationToken); }, 401, "no-login"),
            ("signing in again gives a new session number", async () => { Reply again = await ClubSite.SignInAsync(member, cancellationToken).ConfigureAwait(false); Check.True(member.Visitor.Session != realSession, "a new number"); return again; }, 200, "done"),
            ("the session number from before the sign-in is dead", () => { stranger.Session = realSession; return stranger.GetAsync("/whoami", cancellationToken); }, 401, "no-login"),
            ("a planted session number is replaced at sign-in", async () => { string planted = Forged(member.Visitor.Session!); member.Visitor.Session = planted; Reply again = await ClubSite.SignInAsync(member, cancellationToken).ConfigureAwait(false); Check.True(member.Visitor.Session != planted, "a new number"); return again; }, 200, "done"),
            ("the code step without the password step is refused", () => Json(stranger, "/account/sign-in/code", ("code", member.Codes.Peek())), 401, "sign-in-refused"),
            ("a wrong password is refused", () => Json(stranger, "/account/sign-in", ("email", member.Email), ("password", "wrong password here")), 401, "sign-in-refused"),
            ("an unknown person gets the same answer", () => Json(stranger, "/account/sign-in", ("email", "nobody@example.com"), ("password", "wrong password here")), 401, "sign-in-refused"),
            ("a wrong second code is refused", async () => { await Json(stranger, "/account/sign-in", ("email", member.Email), ("password", ClubSite.Password)).ConfigureAwait(false); return await Json(stranger, "/account/sign-in/code", ("code", "000000")).ConfigureAwait(false); }, 401, "sign-in-refused"),
            ("two sign-ins at once with one password step give one session", async () =>
            {
                Reply step = await Json(stranger, "/account/sign-in", ("email", member.Email), ("password", ClubSite.Password)).ConfigureAwait(false);
                Check.Equal(200, step.Status, step.ToString());
                using var other = new Visitor(site.Kit.Address) { Step = stranger.Step };
                string first = member.Codes.Dequeue();
                string second = member.Codes.Dequeue();
                Reply[] both = await Task.WhenAll(Json(stranger, "/account/sign-in/code", ("code", first)), Json(other, "/account/sign-in/code", ("code", second))).ConfigureAwait(false);
                Check.Equal(1, both.Count(static reply => reply.Status == 200), "only one wins: " + both[0] + " " + both[1]);
                return both.First(static reply => reply.Status != 200);
            }, 401, "sign-in-refused"),
            ("a post from another site is refused", () => member.Visitor.PostAsync("/notes", Visitor.Json(("text", "x")), cancellationToken, site: "cross-site"), 403, "cross-site"),
            ("a sign-in from another site is refused", () => stranger.PostAsync("/account/sign-in", Visitor.Json(("email", member.Email), ("password", ClubSite.Password)), cancellationToken, site: "cross-site"), 403, "cross-site"),
            ("a sign-in with no site header is refused", () => stranger.PostAsync("/account/sign-in", Visitor.Json(("email", member.Email), ("password", ClubSite.Password)), cancellationToken, site: null), 403, "cross-site"),
            ("a read from another site does not carry the person", () => member.Visitor.GetAsync("/whoami", cancellationToken, site: "cross-site"), 401, "no-login"),
            ("plain text is the wrong content type", () => stranger.PostAsync("/account/sign-in", "email=a", cancellationToken, "text/plain"), 415, string.Empty),
            ("an unknown field is refused", () => Json(stranger, "/account/sign-in", ("email", member.Email), ("password", "x"), ("admin", "yes")), 400, "is not a field of this address"),
            ("a missing field is named", () => Json(stranger, "/account/reset/finish", ("password", ClubSite.Password)), 400, "is missing"),
            ("a phone step without its start is refused", () => Json(member.Visitor, "/account/phone/finish", ("code", "123456")), 400, "code-refused"),
            ("an invitation works again only with the same password", async () =>
            {
                await Json(boss.Visitor, "/account/people/invite", ("email", "guest@example.com")).ConfigureAwait(false);
                invitation = ClubSite.CodeIn(await site.MessageAsync("guest@example.com", "invitation", cancellationToken).ConfigureAwait(false));
                Check.Equal(200, (await Json(stranger, "/account/invitation/accept", ("code", invitation), ("password", ClubSite.Password)).ConfigureAwait(false)).Status, "the first time");
                return await Json(stranger, "/account/invitation/accept", ("code", invitation), ("password", "another long password")).ConfigureAwait(false);
            }, 400, "code-refused"),
            ("an invitation is no reset code", () => Json(stranger, "/account/reset/finish", ("code", invitation), ("password", "another long password")), 400, "code-refused"),
            ("a reset code works once", async () =>
            {
                Check.Equal(202, (await Json(stranger, "/account/reset/start", ("email", member.Email)).ConfigureAwait(false)).Status, "asked");
                reset = ClubSite.CodeIn(await site.MessageAsync(member.Email, "reset", cancellationToken).ConfigureAwait(false));
                Check.Equal(204, (await Json(stranger, "/account/reset/finish", ("code", reset), ("password", "a new long password")).ConfigureAwait(false)).Status, "the first time");
                return await Json(stranger, "/account/reset/finish", ("code", reset), ("password", "a third long password")).ConfigureAwait(false);
            }, 400, "code-refused"),
            ("a common password is refused at a reset", () => Json(stranger, "/account/reset/finish", ("code", reset), ("password", "password")), 400, "\"password\""),
            ("a common password in capitals is refused too", () => Json(stranger, "/account/reset/finish", ("code", reset), ("password", "Trustno1")), 400, "\"password\""),
            ("a common password is refused with an invitation", () => Json(stranger, "/account/invitation/accept", ("code", invitation), ("password", "12345678")), 400, "\"password\""),
            ("a reset code is no invitation for another person", () => Json(stranger, "/account/invitation/accept", ("code", reset), ("password", "a third long password")), 400, "code-refused"),
            ("a reset ends the sessions of the person", () => member.Visitor.GetAsync("/whoami", cancellationToken), 401, "no-login"),
            ("the old password no longer signs in", () => ClubSite.SignInAsync(member, cancellationToken), 401, "sign-in-refused"),
            ("the new one does", () => ClubSite.SignInAsync(member, cancellationToken, "a new long password"), 200, "done"),
            ("a warning came about the change", async () => new Reply(200, (await site.MessageAsync(member.Email, "warning", cancellationToken).ConfigureAwait(false)), [], null), 200, "reset code"),
            ("a flood of sign-ups for a known address sends three warnings", async () =>
            {
                for (int at = 0; at < 6; at++)
                {
                    Check.Equal(202, (await Json(stranger, "/account/sign-up", ("email", boss.Email)).ConfigureAwait(false)).Status, "asked");
                }

                await Json(stranger, "/account/sign-up", ("email", "after@example.com")).ConfigureAwait(false);
                await site.MessageAsync("after@example.com", "invitation", cancellationToken).ConfigureAwait(false);
                return new Reply(200, "warnings " + (await site.BodiesAsync(boss.Email, "warning", cancellationToken).ConfigureAwait(false)).Length, [], null);
            }, 200, "warnings 3"),
            ("a sign-up with two addresses in one makes no person", async () =>
                new Reply((int)await site.CountAsync("select count(*) from agni_people where account_name like '%,%'", cancellationToken).ConfigureAwait(false), string.Empty, [], null), 0, string.Empty),
            ("a step cookie with a wide space before its name is no step cookie", () =>
                Task.FromResult(new Reply(AccessCookies.Read(["\u2003" + AccessCookies.ChallengeName + "=planted"], AccessCookies.ChallengeName) is null ? 401 : 200, string.Empty, [], null)), 401, string.Empty),
            ("no new address answers another site", async () =>
            {
                long number = await site.CountAsync("select person_number from agni_people where account_name = '" + member.Email + "'", cancellationToken).ConfigureAwait(false);
                people = number;
                string used = Visitor.Json(("code", invitation), ("password", ClubSite.Password));
                Reply[] replies =
                [
                    await boss.Visitor.PostAsync("/account/people/restart-phone", Visitor.Json(("person", number)), cancellationToken, site: "cross-site").ConfigureAwait(false),
                    await boss.Visitor.PostAsync("/account/people/restart-phone", Visitor.Json(("person", number)), cancellationToken, site: "same-site").ConfigureAwait(false),
                    await stranger.PostAsync("/account/phone/restart", used, cancellationToken, site: "cross-site").ConfigureAwait(false),
                    await stranger.PostAsync("/account/invitation/accept", used, cancellationToken, site: null).ConfigureAwait(false),
                ];
                return replies.FirstOrDefault(static reply => reply.Kind != "cross-site") ?? replies[0];
            }, 403, "cross-site"),
            ("a stranger restarts no phone", () => { stranger.Session = null; return Json(stranger, "/account/people/restart-phone", ("person", people)); }, 401, "no-login"),
            ("a member restarts no phone", () => Json(member.Visitor, "/account/people/restart-phone", ("person", people)), 403, "not-allowed"),
            ("a former manager restarts no phone", async () =>
            {
                Check.Equal(204, (await Json(boss.Visitor, "/account/people/give-role", ("person", people), ("role", "Manager")).ConfigureAwait(false)).Status, "given");
                Check.Equal(404, (await Json(member.Visitor, "/account/people/restart-phone", ("person", 999_999)).ConfigureAwait(false)).Status, "as a manager");
                Check.Equal(204, (await Json(boss.Visitor, "/account/people/take-role", ("person", people), ("role", "Manager")).ConfigureAwait(false)).Status, "taken");
                return await Json(member.Visitor, "/account/people/restart-phone", ("person", people)).ConfigureAwait(false);
            }, 403, "not-allowed"),
            ("the marks of the framework are no roles to give, take or invite with", async () =>
            {
                var replies = new List<Reply>();
                foreach (string mark in new[] { "#closed", "#joining", "#mailed-password", "#phone-restart-by-server" })
                {
                    replies.Add(await Json(boss.Visitor, "/account/people/give-role", ("person", people), ("role", mark)).ConfigureAwait(false));
                    replies.Add(await Json(boss.Visitor, "/account/people/take-role", ("person", people), ("role", mark)).ConfigureAwait(false));
                    replies.Add(await Json(boss.Visitor, "/account/people/invite", ("email", "mark@example.com"), ("role", mark)).ConfigureAwait(false));
                }

                return replies.FirstOrDefault(static reply => reply.Status != 400) ?? replies[0];
            }, 400, "is not a role of this program"),
            ("a very long puzzle and solution are only a wrong sign-in", () => Json(site.Visitor("203.0.113.77"), "/account/sign-in", ("email", member.Email), ("password", "wrong password here"), ("puzzle", new string('A', 7_000)), ("solution", new string('9', 7_000))), 401, "sign-in-refused"),
            ("a weak password uses up no try of an invitation", async () =>
            {
                await Json(boss.Visitor, "/account/people/invite", ("email", "weak@example.com")).ConfigureAwait(false);
                string code = ClubSite.CodeIn(await site.MessageAsync("weak@example.com", "invitation", cancellationToken).ConfigureAwait(false));
                for (int at = 0; at < 7; at++)
                {
                    Check.Equal(400, (await Json(stranger, "/account/invitation/accept", ("code", code), ("password", "password")).ConfigureAwait(false)).Status, "weak");
                }

                return await Json(stranger, "/account/invitation/accept", ("code", code), ("password", ClubSite.Password)).ConfigureAwait(false);
            }, 200, "phone_secret"),
            ("a phone code sent twice at the same moment works once", async () =>
            {
                Check.Equal(204, (await Json(boss.Visitor, "/account/people/restart-phone", ("person", people)).ConfigureAwait(false)).Status, "restarted");
                string code = ClubSite.CodeIn(await site.MessageAsync(member.Email, "phone", cancellationToken).ConfigureAwait(false));
                Task<Reply> Finish() => Json(stranger, "/account/phone/restart", ("code", code), ("password", "a new long password"));
                Reply[] both = await Task.WhenAll(Finish(), Finish()).ConfigureAwait(false);
                Check.Equal(1, both.Count(static reply => reply.Status == 200), "one wins: " + both[0].Status + " " + both[1].Status);
                return both.First(static reply => reply.Status != 200);
            }, 400, "code-refused"),
            ("a made-up invitation code costs no password work", async () =>
            {
                async Task<TimeSpan> TookAsync(string path, string name, string value)
                {
                    long began = Stopwatch.GetTimestamp();
                    for (int at = 0; at < 5; at++)
                    {
                        await Json(stranger, path, (name, value + at), ("password", ClubSite.Password)).ConfigureAwait(false);
                    }

                    return Stopwatch.GetElapsedTime(began);
                }

                TimeSpan work = await TookAsync("/account/sign-in", "email", "nobody@example.com").ConfigureAwait(false);
                TimeSpan madeUp = await TookAsync("/account/invitation/accept", "code", new string('a', 63)).ConfigureAwait(false);
                return new Reply(madeUp < work / 2 ? 400 : 200, string.Empty, [], null);
            }, 400, string.Empty),
        ];
        foreach ((string name, Func<Task<Reply>> ask, int status, string holds) in rows)
        {
            Reply reply = await ask().ConfigureAwait(false);
            seen.Add(reply.Body);
            Check.Equal(status, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
            Check.True(reply.Location is null, name + ": no redirect");
        }

        string log = site.Kit.LogText;
        foreach ((string what, string secret) in new[] { ("a password", ClubSite.Password), ("a new password", "a new long password"), ("an invitation", invitation), ("a reset code", reset), ("a session", realSession), ("a second code", boss.Codes.Peek()) })
        {
            Check.True(!log.Contains(secret, StringComparison.Ordinal), what + " is not in the log");
            Check.True(!seen.Any(body => body.Contains(secret, StringComparison.Ordinal)), what + " is not in an answer");
        }
    }

    [Test]
    private static async Task Known_and_unknown_people_get_the_same_answer_in_the_same_time(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("timing", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        string[] from = ["203.0.113.2", "203.0.113.3", "203.0.113.4", "203.0.113.5"];
        Visitor[] visitors = [.. from.Select(address => site.Visitor(address))];
        (string Name, string Path)[] doors = [("reset", "/account/reset/start"), ("sign-up", "/account/sign-up")];
        foreach ((string name, string path) in doors)
        {
            var known = new List<double>();
            var unknown = new List<double>();
            var answers = new HashSet<string>(StringComparer.Ordinal);
            for (int at = 0; at < 500; at++)
            {
                bool isKnown = at % 2 == 0;
                string email = isKnown ? boss.Email : "nobody" + at + "@example.com";
                long began = Stopwatch.GetTimestamp();
                Reply reply = await visitors[at % visitors.Length].PostAsync(path, Visitor.Json(("email", email)), cancellationToken).ConfigureAwait(false);
                double took = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                Check.Equal(202, reply.Status, name + " try " + at + ": " + reply);
                answers.Add(reply.Body);
                (isKnown ? known : unknown).Add(took);
            }

            Check.Equal(1, answers.Count, name + ": one answer for everyone: " + string.Join(" | ", answers));
            double knownMiddle = Middle(known);
            double unknownMiddle = Middle(unknown);
            Check.True(Math.Abs(knownMiddle - unknownMiddle) <= Math.Max(2.0, 0.5 * Math.Max(knownMiddle, unknownMiddle)),
                name + ": the middle times are close: known " + knownMiddle + " ms, unknown " + unknownMiddle + " ms");
        }
    }

    private static double Middle(List<double> times)
    {
        double[] sorted = [.. times.Order()];
        return sorted[sorted.Length / 2];
    }
}
