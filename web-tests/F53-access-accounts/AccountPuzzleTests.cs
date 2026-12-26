using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using Agni.Web.Tests.Access;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Accounts;

internal static class AccountPuzzleTests
{
    private const string Known = "__Host-known";

    [Test]
    private static async Task Guessing_never_locks_out_the_real_person(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("puzzle", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        const string Nobody = "nobody@example.com";
        async Task AttackAsync(int tries)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string Row(string email) => "insert or replace into agni_slow_down_counters (counter_key, tries, blocked_until, expires_at) values ('account:" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email))) + "', " + tries + ", " + (now + 60_000) + ", " + (now + 3_600_000) + ")";
            await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, Row(boss.Email), Row(Nobody)).ConfigureAwait(false);
        }

        int next = 0;
        Visitor NewBrowser() => site.Visitor("203.0.113." + ++next);
        Task<Reply> Try(Visitor visitor, string email, string password, params (string, object)[] more) =>
            visitor.PostAsync("/account/sign-in", Visitor.Json([("email", email), ("password", password), .. more]), cancellationToken);
        async Task<(string, object)[]> SolvedAsync(Visitor visitor, string email)
        {
            Reply asked = await Try(visitor, email, "a wrong password").ConfigureAwait(false);
            Check.Equal("needs-puzzle", asked.Kind, "a puzzle is asked: " + asked);
            JsonElement puzzle = JsonElement.Parse(asked.Field("puzzle"));
            string text = puzzle.GetProperty("text").GetString()!;
            return [("puzzle", text), ("solution", PuzzleSolver.Solve(text, puzzle.GetProperty("bits").GetInt32(), puzzle.GetProperty("parts").GetInt32()))];
        }

        async Task<Reply> SolveAndTryAsync(Visitor visitor, string email, string password) =>
            await Try(visitor, email, password, await SolvedAsync(visitor, email).ConfigureAwait(false)).ConfigureAwait(false);
        Task<Reply> Code(Visitor visitor) => visitor.PostAsync("/account/sign-in/code", Visitor.Json(("code", boss.Codes.Dequeue())), cancellationToken);
        await AttackAsync(60).ConfigureAwait(false);
        var fresh = new Person(boss.Email, NewBrowser(), boss.Codes);
        (string Name, Func<Task<Reply>> Ask, int Status, string Holds)[] rows =
        [
            ("a browser that signed in before signs in at once", () => ClubSite.SignInAsync(boss, cancellationToken), 200, "done"),
            ("a new browser gets a puzzle", () => Try(fresh.Visitor, boss.Email, ClubSite.Password), 403, "needs-puzzle"),
            ("and signs in with its solution", () => SolveAndTryAsync(fresh.Visitor, boss.Email, ClubSite.Password), 200, "code"),
            ("after the code from the phone", () => Code(fresh.Visitor), 200, "done"),
            ("and is known from then on", () => Try(fresh.Visitor, boss.Email, ClubSite.Password), 200, "code"),
            ("an unknown address gets the same puzzle", () => Try(NewBrowser(), Nobody, ClubSite.Password), 403, "needs-puzzle"),
            ("and the same refusal after it", () => SolveAndTryAsync(NewBrowser(), Nobody, ClubSite.Password), 401, "sign-in-refused"),
            ("as a wrong password of a known one", () => SolveAndTryAsync(NewBrowser(), boss.Email, "a wrong password"), 401, "sign-in-refused"),
            ("a form carries the solution too", async () =>
            {
                Visitor visitor = NewBrowser();
                (string Name, object Value)[] solved = [("email", boss.Email), ("password", ClubSite.Password), .. await SolvedAsync(visitor, boss.Email).ConfigureAwait(false)];
                string form = string.Join('&', solved.Select(static field => field.Name + "=" + Uri.EscapeDataString((string)field.Value)));
                return await visitor.PostAsync("/account/sign-in", form, cancellationToken, "application/x-www-form-urlencoded").ConfigureAwait(false);
            }, 200, "code"),
            ("a solution sent twice at the same moment counts once", async () =>
            {
                (string, object)[] solved = await SolvedAsync(NewBrowser(), boss.Email).ConfigureAwait(false);
                Reply[] both = await Task.WhenAll(Try(NewBrowser(), boss.Email, ClubSite.Password, solved), Try(NewBrowser(), boss.Email, ClubSite.Password, solved)).ConfigureAwait(false);
                Check.Equal(1, both.Count(static reply => reply.Status == 200), "one wins: " + both[0] + " " + both[1]);
                return both.First(static reply => reply.Status != 200);
            }, 403, "needs-puzzle"),
            ("a reset is asked without a puzzle", () => NewBrowser().PostAsync("/account/reset/start", Visitor.Json(("email", boss.Email)), cancellationToken), 202, "if-known"),
            ("signing out everywhere", () => boss.Visitor.PostAsync("/account/sign-out-everywhere", "{}", cancellationToken), 204, string.Empty),
            ("makes every browser new again", () => Try(fresh.Visitor, boss.Email, ClubSite.Password), 403, "needs-puzzle"),
            ("the script for pages needs nobody", () => NewBrowser().GetAsync("/account/puzzle.js", cancellationToken), 200, "agniSignIn"),
        ];
        var puzzles = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, Func<Task<Reply>> ask, int status, string holds) in rows)
        {
            Reply reply = await ask().ConfigureAwait(false);
            Check.Equal(status, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
            if (reply.Kind == "needs-puzzle")
            {
                JsonElement puzzle = JsonElement.Parse(reply.Field("puzzle"));
                puzzles.Add(string.Join(", ", puzzle.EnumerateObject().Select(static field => field.Name == "text" ? field.Name + " " + field.Value.GetString()!.Length : field.Name + " " + field.Value.GetRawText())));
                Check.True(!reply.Body.Contains("example.com", StringComparison.Ordinal), name + ": the puzzle does not show the address: " + reply);
            }

            foreach (string cookie in reply.Cookies.Where(static cookie => cookie.StartsWith(Known, StringComparison.Ordinal)))
            {
                Check.Equal("done", reply.Field("next"), name + ": only both proofs make a browser known");
                foreach (string part in new[] { "; max-age=15552000", "; path=/", "; secure", "; samesite=lax", "; httponly" })
                {
                    Check.True(cookie.Contains(part, StringComparison.OrdinalIgnoreCase), name + ": the cookie has " + part + ": " + cookie);
                }
            }

            if (holds == "agniSignIn")
            {
                Check.Equal("text/javascript; charset=utf-8", reply.Type, "browsers run the script");
                foreach (string refused in new[] { "eval(", "Function(", "innerHTML", "blob:", "http:", "https:" })
                {
                    Check.True(!reply.Body.Contains(refused, StringComparison.Ordinal), "the script keeps the content rules: " + refused);
                }
            }
        }

        Check.Equal(1, puzzles.Count, "known and unknown addresses get puzzles of one shape: " + string.Join(" | ", puzzles));
        Check.True(!site.Kit.LogText.Contains(boss.Visitor.Known ?? "none", StringComparison.Ordinal), "the cookie is not in the log");
    }
}
