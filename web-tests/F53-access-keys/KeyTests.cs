using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agni.Emit;
using Agni.TestRunner;
using Agni.Web.Access;
using Agni.Web.Tests.Access;
using Agni.Web.Tests.Accounts;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.WebTesting;

namespace Agni.Web.Tests.Keys;

internal static partial class KeyTests
{
    private const string OwnerEmail = "feeds@example.com";

    private static string Sample()
    {
        using Stream stream = typeof(KeyTests).Assembly.GetManifestResourceStream("F53-keys/feed.agni") ?? throw new CheckFailedException("The sample feed.agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static async Task<(string Number, string Key)> MakeAsync(Person manager, long owner, string rights, CancellationToken cancellationToken)
    {
        Reply made = await manager.Visitor.PostAsync("/account/keys/make", Visitor.Json(("person", owner), ("name", "Feed " + rights), ("rights", rights), ("days", 30)), cancellationToken).ConfigureAwait(false);
        Check.Equal(201, made.Status, made.ToString());
        return (made.Field("number"), made.Field("key"));
    }

    private static Visitor Program(ClubSite site, string key, string? from = null)
    {
        Visitor program = site.Visitor(from);
        program.Authorization = "Bearer " + key;
        return program;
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

    [Test(TimeoutSeconds = 240)]
    private static async Task Managers_make_list_and_cancel_keys(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("keys", cancellationToken, Sample()).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person staff = await site.InvitedAsync(boss, OwnerEmail, "Staff", cancellationToken).ConfigureAwait(false);
        long owner = await site.CountAsync("select person_number from agni_people where account_name = '" + OwnerEmail + "'", cancellationToken).ConfigureAwait(false);
        string Make(object person, string name, string rights, object days) => Visitor.Json(("person", person), ("name", name), ("rights", rights), ("days", days));
        Task<Reply> Post(Person who, string path, string body, string? from = "same-origin") => who.Visitor.PostAsync(path, body, cancellationToken, site: from);
        Task<Reply> List() => boss.Visitor.GetAsync("/account/keys", cancellationToken);
        (string number, string key) = await MakeAsync(boss, owner, "StockFeed", cancellationToken).ConfigureAwait(false);
        Check.True(Hex64().IsMatch(key), "a key holds 256 random bits: " + key.Length);
        string digest = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(key)));
        Check.Equal(1L, await site.CountAsync("select count(*) from agni_program_keys where key_hash = '" + digest + "'", cancellationToken).ConfigureAwait(false));
        Visitor feed = Program(site, key);
        await RunAsync(
        [
            ("the list names the key", List, 200, "\"name\":\"Feed StockFeed\",\"person\":" + owner + ",\"rights\":[\"StockFeed\"]"),
            ("the list has no more pages", List, 200, "\"next\":null"),
            ("the next page is empty", () => boss.Visitor.GetAsync("/account/keys?after=" + number, cancellationToken), 200, "{\"keys\":[],\"next\":null}"),
            ("a wrong page is refused", () => boss.Visitor.GetAsync("/account/keys?after=x", cancellationToken), 400, "after"),
            ("staff make no keys", () => Post(staff, "/account/keys/make", Make(owner, "a", "StockFeed", 1)), 403, "not-allowed"),
            ("staff see no keys", () => staff.Visitor.GetAsync("/account/keys", cancellationToken), 403, "not-allowed"),
            ("a key makes no keys", () => feed.PostAsync("/account/keys/make", Make(owner, "a", "StockFeed", 1), cancellationToken, site: null), 401, "no-login"),
            ("another site makes no keys", () => Post(boss, "/account/keys/make", Make(owner, "a", "StockFeed", 1), "cross-site"), 403, "cross-site"),
            ("a right no route knows", () => Post(boss, "/account/keys/make", Make(owner, "a", "StockFeed, Manager", 1)), 400, "must be one or more of PriceFeed, StockFeed"),
            ("no right", () => Post(boss, "/account/keys/make", Make(owner, "a", ",", 1)), 400, "rights"),
            ("a year is the longest life", () => Post(boss, "/account/keys/make", Make(owner, "a", "StockFeed", 366)), 400, "at most 365"),
            ("an end is needed", () => Post(boss, "/account/keys/make", Visitor.Json(("person", owner), ("name", "a"), ("rights", "StockFeed"))), 400, "days"),
            ("a name on two lines", () => Post(boss, "/account/keys/make", Make(owner, "a\nb", "StockFeed", 1)), 400, "name"),
            ("a name with half a letter", () => Post(boss, "/account/keys/make", "{\"person\":1,\"name\":\"\\ud800\",\"rights\":\"StockFeed\",\"days\":1}"), 400, "is not JSON"),
            ("a name on two lines with another line end", () => Post(boss, "/account/keys/make", Make(owner, "a\u2028b", "StockFeed", 1)), 400, "name"),
            ("a name that turns the text around", () => Post(boss, "/account/keys/make", Make(owner, "a\u202Eb", "StockFeed", 1)), 400, "name"),
            ("a person who does not exist", () => Post(boss, "/account/keys/make", Make(999_999, "a", "StockFeed", 1)), 404, "no-person"),
            ("the key works", () => feed.GetAsync("/stock", cancellationToken, site: null), 200, "stock"),
            ("a key that does not exist is not cancelled", () => Post(boss, "/account/keys/cancel", Visitor.Json(("number", Guid.NewGuid().ToString("N")))), 404, "no-key"),
            ("a manager cancels the key", () => Post(boss, "/account/keys/cancel", Visitor.Json(("number", number))), 204, string.Empty),
            ("it is refused from the next request", () => feed.GetAsync("/stock", cancellationToken, site: null), 401, "no-login"),
            ("it is cancelled once", () => Post(boss, "/account/keys/cancel", Visitor.Json(("number", number))), 404, "no-key"),
            ("it left the list", List, 200, "{\"keys\":[],\"next\":null}"),
        ]).ConfigureAwait(false);
        (_, string second) = await MakeAsync(boss, owner, "PriceFeed", cancellationToken).ConfigureAwait(false);
        string listed = (await List().ConfigureAwait(false)).Body;
        Check.True(!Hex64().IsMatch(listed), "the list shows no key and no hash: " + listed);
        await RunAsync(
        [
            ("closing the owner's account", () => Post(boss, "/account/people/close", Visitor.Json(("person", owner))), 204, string.Empty),
            ("ends the key", () => Program(site, second).GetAsync("/prices", cancellationToken, site: null), 401, "no-login"),
            ("a closed person gets no key", () => Post(boss, "/account/keys/make", Make(owner, "a", "StockFeed", 1)), 404, "no-person"),
            ("opening the account again", () => Post(boss, "/account/people/reopen", Visitor.Json(("person", owner))), 204, string.Empty),
            ("does not bring the key back", () => Program(site, second).GetAsync("/prices", cancellationToken, site: null), 401, "no-login"),
            ("manager work needs fresh proof", async () => { await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, "update agni_sessions set started_at = started_at - 600000").ConfigureAwait(false); return await List().ConfigureAwait(false); }, 403, "needs-fresh-proof"),
        ]).ConfigureAwait(false);
        string made = await site.MessageAsync(OwnerEmail, "warning", cancellationToken).ConfigureAwait(false);
        string cancelled = await site.MessageAsync(OwnerEmail, "warning", cancellationToken, skip: 1).ConfigureAwait(false);
        Check.True(made.Contains("was made in your name: Feed StockFeed", StringComparison.Ordinal) && !Hex64().IsMatch(made), made);
        Check.True(cancelled.Contains("was cancelled: Feed StockFeed", StringComparison.Ordinal), cancelled);
        Check.True(!site.Kit.LogText.Contains(key, StringComparison.OrdinalIgnoreCase) && !site.Kit.LogText.Contains(digest, StringComparison.OrdinalIgnoreCase), "the log holds no key");
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task A_key_opens_only_what_it_was_given(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("key-use", cancellationToken, Sample()).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        long owner = await site.CountAsync("select person_number from agni_people", cancellationToken).ConfigureAwait(false);
        (string number, string key) = await MakeAsync(boss, owner, "StockFeed", cancellationToken).ConfigureAwait(false);
        (_, string expired) = await MakeAsync(boss, owner, "PriceFeed", cancellationToken).ConfigureAwait(false);
        await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, "update agni_program_keys set expires_at = 1 where key_name = 'Feed PriceFeed'").ConfigureAwait(false);
        Visitor feed = Program(site, key);
        Visitor mixed = Program(site, key);
        mixed.Session = boss.Visitor.Session;
        Visitor wrongWithCookie = Program(site, new string('A', 64));
        wrongWithCookie.Session = boss.Visitor.Session;
        Visitor plain = site.Visitor();
        Visitor form = site.Visitor();
        form.Session = key;
        Visitor basic = site.Visitor();
        basic.Authorization = "Basic " + key;
        Visitor small = site.Visitor();
        small.Authorization = "bearer " + key;
        Task<Reply> Get(Visitor who, string path, string? from = null) => who.GetAsync(path, cancellationToken, from);
        Task<Reply> Add(Visitor who, string text, string? from = null) => who.PostAsync("/stock", Visitor.Json(("text", text)), cancellationToken, site: from);
        await RunAsync(
        [
            ("its own route", () => Get(feed, "/stock"), 200, "stock"),
            ("a change without browser headers", () => Add(feed, "one"), 200, "1"),
            ("the word bearer in small letters", () => Get(small, "/stock"), 200, "stock"),
            ("a route for another key", () => Get(feed, "/prices"), 403, "This key may not do this"),
            ("a route for every signed-in person", () => Get(feed, "/whoami"), 401, "no-login"),
            ("a route for a role", () => Get(feed, "/staff"), 401, "no-login"),
            ("the address of the login", () => Get(feed, "/account/me"), 401, "no-login"),
            ("the people", () => Get(feed, "/account/people"), 401, "no-login"),
            ("signing the owner out", () => feed.PostAsync("/account/sign-out-everywhere", string.Empty, cancellationToken, site: null), 401, "no-login"),
            ("a public route", () => Get(feed, "/open"), 200, "open"),
            ("a key beside a manager's cookie counts alone", () => Get(mixed, "/whoami"), 401, "no-login"),
            ("and is not blocked", () => Get(mixed, "/stock"), 200, "stock"),
            ("nor lends its rights to the cookie", () => Get(mixed, "/account/people"), 401, "no-login"),
            ("a wrong key hides the cookie too", () => Add(wrongWithCookie, "two", "same-origin"), 401, "no-login"),
            ("the cookie alone changes from its own site", () => Add(boss.Visitor, "three", "same-origin"), 200, "1"),
            ("but not from another site", () => Add(boss.Visitor, "four", "cross-site"), 403, "cross-site"),
            ("and not without browser headers", () => Add(boss.Visitor, "five"), 401, "no-login"),
            ("a key from an app that names its own origin", () => Add(feed, "six", "cross-site"), 200, "1"),
            ("a key in the address", () => Get(plain, "/stock?key=" + key), 401, "no-login"),
            ("a key as the path", () => Get(plain, "/" + key), 404, "not-found"),
            ("a key in a form", () => plain.PostAsync("/stock", "key=" + key, cancellationToken, "application/x-www-form-urlencoded", site: null), 401, "no-login"),
            ("a key in a cookie", () => Get(form, "/stock"), 401, "no-login"),
            ("a key under another word", () => Get(basic, "/stock"), 401, "no-login"),
        ]).ConfigureAwait(false);
        await RealSqlite.RunAsync(site.Kit.Database, cancellationToken, "update agni_program_keys set revoked_at = 1 where key_id = '" + number + "'").ConfigureAwait(false);
        string[] refused = new string[3];
        string[] wrong = [key, expired, new string('B', 64)];
        for (int at = 0; at < wrong.Length; at++)
        {
            Reply reply = await Get(Program(site, wrong[at]), "/stock").ConfigureAwait(false);
            refused[at] = RequestNumber().Replace(reply.ToString(), string.Empty);
        }

        Check.True(refused[0].StartsWith("401 ", StringComparison.Ordinal) && refused.Distinct().Count() == 1, "cancelled on another server, expired and unknown keys get one answer: " + string.Join("\n", refused));
        Check.Equal(2L, await site.CountAsync("select count(*) from agni_changes where changed_by = '" + owner + " key " + number + "'", cancellationToken).ConfigureAwait(false));
        Check.Equal(1L, await site.CountAsync("select count(*) from agni_changes where changed_by = '" + owner + "'", cancellationToken).ConfigureAwait(false));
        await site.Kit.StopAsync().ConfigureAwait(false);
        string log = site.Kit.LogText;
        Check.True(log.Contains("\"userNumber\":\"key " + number + "\"", StringComparison.Ordinal), "the log names the key: " + log);
        Check.True(!wrong.Any(secret => log.Contains(secret, StringComparison.OrdinalIgnoreCase)), "the log holds no key: " + log);
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task Wrong_keys_are_slowed_and_a_real_key_is_not(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("key-guess", cancellationToken, Sample()).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        (_, string key) = await MakeAsync(boss, 1, "StockFeed", cancellationToken).ConfigureAwait(false);
        const string From = "192.0.2.7";
        for (int tries = 0; tries < 20; tries++)
        {
            Check.Equal(401, (await Program(site, AccessTokens.Create(), From).GetAsync("/stock", cancellationToken, site: null).ConfigureAwait(false)).Status, "try " + tries);
        }

        await RunAsync(
        [
            ("the next guess waits", () => Program(site, AccessTokens.Create(), From).GetAsync("/stock", cancellationToken, site: null), 429, "too-many"),
            ("a guess elsewhere does not", () => Program(site, AccessTokens.Create(), "198.51.100.9").GetAsync("/stock", cancellationToken, site: null), 401, "no-login"),
            ("the real key works from the same network", () => Program(site, key, From).GetAsync("/stock", cancellationToken, site: null), 200, "stock"),
            ("a wrong key does not close an open page", () => Program(site, AccessTokens.Create(), From).GetAsync("/open", cancellationToken, site: null), 200, "open"),
        ]).ConfigureAwait(false);
    }

    [Test(TimeoutSeconds = 120)]
    private static async Task Keys_end_and_are_limited_in_every_store(CancellationToken cancellationToken)
    {
        string folder = Directory.CreateDirectory(Path.Combine(FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!, "artifacts", "web-key-tests-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string file = Path.Combine(folder, "keys.db");
            await RealSqlite.RunAsync(file, cancellationToken, AccessTables.Script(AccessDatabase.Sqlite)).ConfigureAwait(false);
            using var memory = new MemoryAccessStore();
            var sqliteClock = new LoginClock();
            await using SqlAccessStore sqlite = await SqlAccessStore.OpenAsync(AccessDatabase.Sqlite, RealSqlite.Factory, "Data Source=" + file + ";Foreign Keys=True", sqliteClock, false, cancellationToken).ConfigureAwait(false);
            foreach ((string name, IAccessStore store, LoginClock clock) in new (string, IAccessStore, LoginClock)[] { ("memory", memory, new LoginClock()), ("sqlite", sqlite, sqliteClock) })
            {
                var changes = new List<AccessChange>();
                var login = new AccessLogin(store, clock, RandomNumberGenerator.GetBytes(32), onChange: changes.Add);
                long owner = (await login.EnrollAsync("owner@example.com", "correct horse battery", cancellationToken).ConfigureAwait(false))!.PersonNumber;
                long other = (await login.EnrollAsync("other@example.com", "correct horse battery", cancellationToken).ConfigureAwait(false))!.PersonNumber;
                MadeKey first = await login.MakeKeyAsync(owner, " Feed ", ["StockFeed", "PriceFeed", "StockFeed"], 1, cancellationToken).ConfigureAwait(false);
                ProgramKeyEntry? found = await login.FindKeyAsync(first.Secret!, cancellationToken).ConfigureAwait(false);
                Check.Equal("Feed|PriceFeed,StockFeed|" + owner, found is null ? "none" : found.Name + "|" + string.Join(",", found.Rights) + "|" + found.Person, name);
                for (int more = 1; more < AccessLogin.KeysPerPerson; more++)
                {
                    Check.Equal(KeyChange.Done, (await login.MakeKeyAsync(owner, "k" + more, ["StockFeed"], 365, cancellationToken).ConfigureAwait(false)).Change, name);
                }

                (string Row, long Person, string Name, string[] Rights, int Days, KeyChange Change)[] rows =
                [
                    ("one key too many", owner, "k", ["StockFeed"], 1, KeyChange.TooMany),
                    ("another person", other, "k", ["StockFeed"], 1, KeyChange.Done),
                    ("nobody", 999, "k", ["StockFeed"], 1, KeyChange.NoPerson),
                    ("no name", other, " ", ["StockFeed"], 1, KeyChange.WrongInput),
                    ("a long name", other, new string('k', AccessLogin.LongestKeyName + 1), ["StockFeed"], 1, KeyChange.WrongInput),
                    ("no right", other, "k", [], 1, KeyChange.WrongInput),
                    ("no life", other, "k", ["StockFeed"], 0, KeyChange.WrongInput),
                    ("a long life", other, "k", ["StockFeed"], 366, KeyChange.WrongInput),
                ];
                foreach ((string row, long person, string shown, string[] rights, int days, KeyChange change) in rows)
                {
                    Check.Equal(change, (await login.MakeKeyAsync(person, shown, rights, days, cancellationToken).ConfigureAwait(false)).Change, name + ": " + row);
                }

                Check.Equal(11, changes.Count(static change => change.Kind == AccessChangeKind.ProgramKeyMade), name);
                IReadOnlyList<ProgramKeyEntry> page = await login.ListKeysAsync(string.Empty, 6, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<ProgramKeyEntry> rest = await login.ListKeysAsync(page[^1].Number, 6, cancellationToken).ConfigureAwait(false);
                Check.Equal("6 5 11", page.Count + " " + rest.Count + " " + page.Concat(rest).Select(static key => key.Id).Distinct().Count(), name);
                clock.Advance(TimeSpan.FromDays(1));
                Check.True(await login.FindKeyAsync(first.Secret!, cancellationToken).ConfigureAwait(false) is null, name + ": the key ends on time");
                Check.Equal(KeyChange.Done, (await login.MakeKeyAsync(owner, "again", ["StockFeed"], 1, cancellationToken).ConfigureAwait(false)).Change, name + ": an ended key gives its place back");
                TimeSpan wait = TimeSpan.Zero;
                for (int wrong = 0; wrong < 21; wrong++)
                {
                    wait = await login.CountWrongKeyAsync(IPAddress.Parse("192.0.2.1"), cancellationToken).ConfigureAwait(false);
                }

                Check.Equal(TimeSpan.FromSeconds(2), wait, name);
            }

            sqliteClock.Advance(TimeSpan.FromDays(366));
            await sqlite.CleanUpAsync(cancellationToken).ConfigureAwait(false);
            foreach (string table in new[] { "agni_program_keys", "agni_program_key_rights" })
            {
                Check.Equal(0L, await RealSqlite.CountAsync(file, "select count(*) from " + table, cancellationToken).ConfigureAwait(false), table + " is cleaned up");
            }
        }
        finally
        {
            RealSqlite.ReleaseFiles();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task A_test_calls_as_a_program_with_a_key(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("feed", Sample(), cancellationToken).ConfigureAwait(false);
        await kit.CreateDatabaseAsync(cancellationToken).ConfigureAwait(false);
        TestBuild build = await kit.BuildTestsAsync(cancellationToken).ConfigureAwait(false);
        string[] answers = await kit.RunTestsAsync(build, cancellationToken).ConfigureAwait(false);
        Check.Equal("passed, no change|passed, 1 changes by 1 people, 0 unknown", string.Join("|", answers));
        string source = Sample();
        source = source[..source.IndexOf("test \"", StringComparison.Ordinal)];
        (string Body, string Code, string Says)[] rows =
        [
            ("shop.program()", "AGNI4070", "keys: [StockFeed]"),
            ("shop.program(\"feed\")", "AGNI4070", "keys: [StockFeed]"),
            ("shop.program(keys: [])", "AGNI4070", "keys: [StockFeed]"),
            ("shop.program(keys: StockFeed)", "AGNI4070", "keys: [StockFeed]"),
            ("shop.program(keys: [3])", "AGNI4070", "This is an Int"),
            ("shop.program(keys: [Staff])", "AGNI4070", "the keys of the program are the cases of Program"),
            ("shop.visitor(\"a@example.com\", keys: [StockFeed])", "AGNI4053", "no 'keys:'"),
            ("shop.robot()", "AGNI4053", "program(keys: [...])"),
        ];
        foreach ((string body, string code, string says) in rows)
        {
            string[] errors = await WebTestKit.ErrorsAsync(source + "test \"x\" {\n    let shop = await test_server()\n    let feed = " + body + "\n}\n", web: true, cancellationToken).ConfigureAwait(false);
            errors = [.. errors.Where(static error => !error.StartsWith("AGNI3711", StringComparison.Ordinal) && !error.StartsWith("AGNI3870", StringComparison.Ordinal))];
            Check.True(errors.Length > 0 && errors.All(error => error.StartsWith(code, StringComparison.Ordinal) && error.Contains(says, StringComparison.Ordinal)), body + "\n" + string.Join("\n", errors));
        }
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task The_description_and_the_guide_show_the_key(CancellationToken cancellationToken)
    {
        await using AccountsKit kit = await AccountsKit.OpenAsync("key-tools", Sample(), tables: true, cancellationToken).ConfigureAwait(false);
        Check.Equal(string.Empty, await kit.DescribeAsync(cancellationToken).ConfigureAwait(false));
        (int code, string output, string error) = await kit.ToolAsync(cancellationToken, "describe", kit.Main).ConfigureAwait(false);
        Check.Equal(0, code, output + error);
        JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(kit.Folder, "main.openapi.json"), cancellationToken).ConfigureAwait(false))!;
        (string Path, string Holds)[] rows =
        [
            ("components.securitySchemes.programKey.type", "\"http\""),
            ("components.securitySchemes.programKey.scheme", "\"bearer\""),
            ("paths./stock.get.security", "[{\"programKey\":[]}]"),
            ("paths./stock.post.x-agni-access", "[\"Manager\",\"key StockFeed\",\"key PriceFeed\"]"),
            ("paths./open.get.security", "[]"),
            ("paths./whoami.get.security", "[{\"signIn\":[]}]"),
            ("paths./stock.post.security", "[{\"signIn\":[]},{\"programKey\":[]}]"),
            ("components.securitySchemes.signIn.in", "\"cookie\""),
            ("components.securitySchemes.signIn.name", "\"__Host-session\""),
        ];
        foreach ((string path, string holds) in rows)
        {
            JsonNode? node = path.Split('.').Aggregate((JsonNode?)document, static (at, step) => at?[step]);
            Check.Equal(holds, node?.ToJsonString() ?? "null", path);
        }

        (_, string routes, _) = await kit.ToolAsync(cancellationToken, "routes", kit.Main).ConfigureAwait(false);
        Check.True(routes.Contains("key StockFeed", StringComparison.Ordinal), routes);
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        string guide = (await File.ReadAllTextAsync(Path.Combine(root, "skills", "agni", "WEB-ACCOUNTS.md"), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        string section = guide[guide.IndexOf("\n## Keys for programs\n", StringComparison.Ordinal)..];
        const string Fence = "```agni\n";
        int start = section.IndexOf(Fence, StringComparison.Ordinal) + Fence.Length;
        string example = section[start..section.IndexOf("```", start, StringComparison.Ordinal)];
        Check.Equal(string.Empty, string.Join("\n", await WebTestKit.ErrorsAsync(example, web: true, cancellationToken).ConfigureAwait(false)));
        foreach (string source in new[] { example, Sample() })
        {
            using WebTestKit form = await WebTestKit.OpenAsync("key-form", source, cancellationToken).ConfigureAwait(false);
            (code, output) = await WebTestKit.ToolAsync(cancellationToken, "fmt", form.Main).ConfigureAwait(false);
            Check.Equal(0, code, output);
            Check.Equal(source, (await File.ReadAllTextAsync(form.Main, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n"));
        }
    }

    [GeneratedRegex("[0-9A-Fa-f]{64}")]
    private static partial Regex Hex64();

    [GeneratedRegex("\"number\":\"[0-9A-F]+\"")]
    private static partial Regex RequestNumber();
}
