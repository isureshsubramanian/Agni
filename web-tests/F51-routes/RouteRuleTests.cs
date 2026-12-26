using System.Diagnostics;
using Agni.Cli;
using Agni.Lock;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Web.Tests.Server;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Tests.Routes;

internal static class RouteRuleTests
{
    private static readonly string[] s_codes = ["AGNI3897", "AGNI3898", "AGNI3899", "AGNI3937", "AGNI3938", "AGNI3939"];

    [Test]
    private static async Task Print_and_log_follow_the_route_rules(CancellationToken cancellationToken)
    {
        const string Person = "record Person {\n    id: Int\n    email: Email personal\n    name: Text personal\n}\n\n";
        string route = RouteCode.Intent + "get \"/items/{id}\" access public\nfn item(id: ItemId) -> Int {\n";
        string asked = RouteCode.Accounts + RouteCode.Intent + "get \"/who\" access signed_in\nfn who(user: User) -> Int {\n";
        static string Sending(string line) => RouteCode.Accounts.Replace("    return Ok()", "    " + line + "\n    return Ok()", StringComparison.Ordinal) + "fn main() {\n}\n";
        const string Serve = "async fn main() {\n    print(\"starting\")\n    await serve()\n    print(\"stopped\")\n}\n";
        (string Code, string Source, bool Web, string Says)[] rows =
        [
            ("AGNI3897", route + "    print(\"asked\")\n    return id\n}\n", true, "log("),
            ("AGNI3897", route + "    return shout(id)\n}\n\nfn shout(n: Int) -> Int {\n    print(\"{n}\")\n    return n\n}\n", true, "get \"/items/{id}\" access public"),
            ("AGNI3897", route + "    let call = noisy\n    return call()\n}\n\nfn noisy() -> Int {\n    print(\"x\")\n    return 1\n}\n", true, "a web server has no screen"),
            (string.Empty, route + "    return id\n}\n\nfn helper() {\n    print(\"only main\")\n}\n\n" + Serve.Replace("    await serve()", "    helper()\n    await serve()", StringComparison.Ordinal), true, string.Empty),
            (string.Empty, route + "    return id\n}\n\ntest \"prints\" {\n    print(\"{item(3)}\")\n}\n", true, string.Empty),
            (string.Empty, "fn main() {\n    print(\"no routes\")\n}\n", true, string.Empty),
            (string.Empty, "fn main() {\n    print(\"no web\")\n}\n", false, string.Empty),
            ("AGNI3898", "fn main() {\n    log(\"Started\", count: 1)\n}\n", false, "print"),
            (string.Empty, "fn log(text: Text) {\n    print(text)\n}\n\nfn main() {\n    log(\"own\")\n}\n", false, string.Empty),
            (string.Empty, "fn twice(log: Int) -> Int {\n    return log * 2\n}\n\nfn main() {\n    let log = twice(2)\n    print(\"{log}\")\n}\n", true, string.Empty),
            (string.Empty, route + "    let size: Byte = 3\n    log(\"Item asked\", item: id, kilos: 2.5, fresh: true, size: size, word: \"tea\", day: Date.from(\"2026-12-25\").unwrap(), sort: Newest)\n    return id\n}\n", true, string.Empty),
            (string.Empty, route + "    log(\"Item asked\")\n    log(\"Item asked again\", when: now())\n    return id\n}\n\n" + Serve.Replace("print(\"starting\")", "log(\"Starting\", items: 3)", StringComparison.Ordinal), true, string.Empty),
            ("AGNI3899", route + "    log(\"Key used\", key: test_secret(\"k\"))\n    return id\n}\n", true, "Secret"),
            ("AGNI3899", route + "    log(\"Mail\", to: Email.from(\"a@b.co\").unwrap())\n    return id\n}\n", true, "Email"),
            ("AGNI3899", route + "    log(\"Item\", item: Item(name: \"tea\"))\n    return id\n}\n", true, "many values"),
            ("AGNI3899", route + "    log(\"Items\", ids: [1, 2])\n    return id\n}\n", true, "many values"),
            ("AGNI3899", route + "    let maybe: Int? = None\n    log(\"Maybe\", count: maybe)\n    return id\n}\n", true, "absent"),
            ("AGNI3899", route + "    log(\"Role\", role: Boss(level: 2))\n    return id\n}\n", true, "choices without fields"),
            ("AGNI3937", route + "    log(\"Item {id} asked\")\n    return id\n}\n", true, "fixed text"),
            ("AGNI3937", route + "    log(\"Item asked\", id)\n    return id\n}\n", true, "name"),
            ("AGNI3937", route + "    log(\"Item asked\", item: id, item: 2)\n    return id\n}\n", true, "twice"),
            ("AGNI3937", route + "    log(\"\")\n    return id\n}\n", true, "fixed text"),
            ("AGNI3937", route + "    log(message: \"Item asked\")\n    return id\n}\n", true, "fixed text"),
            ("AGNI3938", Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    log(\"Person seen\", who: person.name)\n    return id\n}\n", true, "personal"),
            (string.Empty, Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    log(\"Person seen\", person: person.id)\n    return id\n}\n", true, string.Empty),
            ("AGNI3938", Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    log(\"Person seen\", who: \"{person.name}\")\n    return id\n}\n", true, "personal"),
            ("AGNI3938", Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    log(\"Person seen\", who: if id == 1 { person.name } else { \"\" })\n    return id\n}\n", true, "personal"),
            ("AGNI3938", Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    match person {\n        Person(_, _, who) => log(\"Person seen\", who: who)\n    }\n    return id\n}\n", true, "personal"),
            ("AGNI3938", Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    match person.name {\n        \"Bob\" => log(\"Bob\")\n        who => log(\"Person seen\", who: who)\n    }\n    return id\n}\n", true, "personal"),
            ("AGNI3938", "record Guest {\n    phone: Text? personal\n    names: List<Text> personal\n}\n\n" + route + "    let guest = Guest(phone: Some(\"1\"), names: [\"Ann\"])\n    match guest.phone {\n        Some(number) => log(\"Guest\", phone: number)\n        None => log(\"No phone\")\n    }\n    return id\n}\n", true, "personal"),
            ("AGNI3938", "record Guest {\n    names: List<Text> personal\n}\n\n" + route + "    let guest = Guest(names: [\"Ann\"])\n    for name in guest.names {\n        log(\"Guest\", name: name)\n    }\n    return id\n}\n", true, "personal"),
            ("AGNI3938", "record Guest {\n    name: Text personal\n\n    fn greet() {\n        log(\"Guest\", name: name)\n    }\n}\n\n" + route + "    Guest(name: \"Ann\").greet()\n    return id\n}\n", true, "personal"),
            (string.Empty, Person + route + "    let person = Person(id: id, email: \"a@b.co\", name: \"Ann\")\n    match find(person.name) {\n        Some(found) => log(\"Person found\", person: found.id)\n        None => log(\"Nobody found\")\n    }\n    return id\n}\n\nfn find(name: Text) -> Person? {\n    return None\n}\n", true, string.Empty),
            ("AGNI3938", asked + "    log(\"Seen\", who: \"{user.email}\")\n    return user.id\n}\n", true, "personal"),
            ("AGNI3938", asked + "    log(\"Seen\", who: user.email)\n    return user.id\n}\n", true, "personal"),
            (string.Empty, asked + "    log(\"Seen\", who: user.id)\n    return user.id\n}\n", true, string.Empty),
            ("AGNI3938", Sending("log(\"Sending\", to: \"{message.to}\")"), true, "personal"),
            ("AGNI3899", Sending("log(\"Sending\", text: message.text)"), true, "Secret"),
            ("AGNI3897", Sending("print(message.kind)"), true, "'on account_message'"),
            ("AGNI3939", "record Person {\n    email: Email personal personal\n}\n\n" + route + "    return id\n}\n", true, "once"),
            (string.Empty, "record Person {\n    personal: Bool\n    email: Email json \"mail\" personal\n}\n\n" + route + "    let personal = 1\n    return id + personal\n}\n", true, string.Empty),
        ];
        var wrong = new List<string>();
        foreach (var row in rows)
        {
            CheckedFile file = await RouteCode.CheckAsync(RouteCode.PlainKinds + row.Source, cancellationToken, row.Web).ConfigureAwait(false);
            string[] all = RouteCode.Errors(file.AllDiagnostics);
            string[] errors = [.. all.Where(static code => s_codes.Contains(code, StringComparer.Ordinal)).Distinct()];
            bool fine = row.Code.Length == 0
                ? all.Where(static code => code != "AGNI3895").ToArray().Length == 0
                : string.Equals(row.Code, string.Join(",", errors), StringComparison.Ordinal)
                    && file.AllDiagnostics.First(d => d.Code == row.Code).Message.Contains(row.Says, StringComparison.Ordinal);
            if (!fine)
            {
                wrong.Add(row.Source + "\n" + RouteCode.Shown(file.AllDiagnostics));
            }
        }

        Check.Equal(string.Empty, string.Join("\n----\n", wrong));
        const string Printed = "record Person {\n    id: Int\n    email: Email personal\n}\n\nfn main() {\n    let p = Person(id: 1, email: \"a@b.co\")\n    print(\"{p}\")\n}\n";
        Check.Equal("Person(id: 1, email: (personal))", await RunTextAsync(Printed, cancellationToken).ConfigureAwait(false));
        const string Failed = "choice Trouble {\n    Unknown(who: Text personal, code: Int)\n}\n\nfn fail() -> Result<Int, Trouble> {\n    return Err(Unknown(who: \"Ann\", code: 1))\n}\n\nfn main() {\n    print(\"{fail()} {[Unknown(who: \"Ann\", code: 2)]}\")\n}\n";
        Check.Equal("Err(Unknown(who: (personal), code: 1)) [Unknown(who: (personal), code: 2)]", await RunTextAsync(Failed, cancellationToken).ConfigureAwait(false));
        string folder = RouteCode.Folder("personal");
        try
        {
            string tested = Failed + "\ntest \"personal\" {\n    let shown = \"{fail()}\"\n    assert shown == \"Err(Unknown(who: (personal), code: 1))\"\n}\n";
            await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), tested, cancellationToken).ConfigureAwait(false);
            ProcessResult ran = await RouteCode.CliAsync(folder, ["test", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, ran.ExitCode, "agni test hides personal fields too\n" + ran.Output + ran.Error);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Check.Equal(new string('a', Runtime.ProgramLogLine.MostValueLength), Runtime.ProgramLogLine.Clean(new string('a', 1000)));
        Check.Equal("one two", Runtime.ProgramLogLine.Clean("one\ntwo"));
        Check.Equal("a b", Runtime.ProgramLogLine.Clean("a\u2029b"));
    }

    [Test]
    private static async Task Health_answers_need_no_login_and_ask_the_database_once(CancellationToken cancellationToken)
    {
        (string What, string Method, string Path, Func<CancellationToken, Task<bool>>? Reach, int Status, string Body, int Logged)[] rows =
        [
            ("alive", "GET", HealthAnswers.Live, static _ => Task.FromResult(false), 200, "ok", 0),
            ("alive, asked for the head", "HEAD", HealthAnswers.Live, null, 200, string.Empty, 0),
            ("ready without a database", "GET", HealthAnswers.Ready, null, 200, "ok", 0),
            ("ready with a database", "GET", HealthAnswers.Ready, static _ => Task.FromResult(true), 200, "ok", 0),
            ("the database says no", "GET", HealthAnswers.Ready, static _ => Task.FromResult(false), 503, "not ready", 1),
            ("the database fails", "GET", HealthAnswers.Ready, static _ => Task.FromException<bool>(new InvalidOperationException("down")), 503, "not ready", 1),
            ("the database is too slow", "GET", HealthAnswers.Ready, Never, 503, "not ready", 1),
        ];
        foreach (var row in rows)
        {
            var log = new HealthLog();
            var health = new HealthAnswers(row.Reach, log, TimeProvider.System);
            DefaultHttpContext context = MemoryRequest.Make(row.Method, row.Path);
            context.Request.Path = row.Path;
            Check.True(HealthAnswers.Handles(context), row.What);
            long began = Stopwatch.GetTimestamp();
            await health.AnswerAsync(context).ConfigureAwait(false);
            Check.True(Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(3), row.What + " took " + Stopwatch.GetElapsedTime(began));
            Check.Equal(row.Status, context.Response.StatusCode, row.What);
            Check.Equal(row.Body, MemoryRequest.Body(context), row.What);
            Check.Equal("text/plain; charset=utf-8", context.Response.ContentType, row.What);
            Check.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString(), row.What);
            Check.Equal(row.Logged, log.Lines.Count, row.What);
        }

        foreach ((string method, string path) in new[] { ("POST", HealthAnswers.Ready), ("GET", "/health"), ("GET", "/health/live/more"), ("GET", "/Health/live") })
        {
            DefaultHttpContext other = MemoryRequest.Make(method, path);
            other.Request.Path = path;
            Check.True(!HealthAnswers.Handles(other), method + " " + path + " is no health question");
        }

        DefaultHttpContext carrying = MemoryRequest.Make("GET", HealthAnswers.Live);
        carrying.Request.Path = HealthAnswers.Live;
        carrying.Request.ContentLength = 5;
        Check.True(!HealthAnswers.Handles(carrying), "a health question with a body goes through every limit of the request layer");
        carrying.Request.ContentLength = null;
        carrying.Request.Headers.TransferEncoding = "chunked";
        Check.True(!HealthAnswers.Handles(carrying), "a health question with a chunked body goes through every limit of the request layer");

        var quiet = new HealthLog();
        var down = new HealthAnswers(static async stop =>
        {
            await Task.Delay(300, stop).ConfigureAwait(false);
            return false;
        }, quiet, TimeProvider.System);
        DefaultHttpContext[] refused = [.. Enumerable.Range(0, 40).Select(static _ => MemoryRequest.Make("GET", HealthAnswers.Ready))];
        using var gone = new CancellationTokenSource();
        foreach (DefaultHttpContext context in refused)
        {
            context.Request.Path = HealthAnswers.Ready;
        }

        await Task.WhenAll(refused.Select(context => Task.Run(() => down.AnswerAsync(context), cancellationToken))).ConfigureAwait(false);
        Check.True(refused.All(static context => context.Response.StatusCode == 503), "every asker hears not ready");
        for (int i = 0; i < 5; i++)
        {
            DefaultHttpContext next = MemoryRequest.Make("GET", HealthAnswers.Ready);
            next.Request.Path = HealthAnswers.Ready;
            await down.AnswerAsync(next).ConfigureAwait(false);
            Check.Equal(503, next.Response.StatusCode, "the answer is kept for a moment");
        }

        Check.Equal(1, quiet.Lines.Count, "forty askers at once and five after them write one line");
        Check.Equal(1, down.Questions, "one asker after the other cannot keep the database busy");
        DefaultHttpContext left = MemoryRequest.Make("GET", HealthAnswers.Ready);
        left.Request.Path = HealthAnswers.Ready;
        left.RequestAborted = gone.Token;
        var alone = new HealthLog();
        Task leaving = new HealthAnswers(Never, alone, TimeProvider.System).AnswerAsync(left);
        await gone.CancelAsync().ConfigureAwait(false);
        await leaving.ConfigureAwait(false);
        Check.Equal(0, alone.Lines.Count, "a visitor who leaves is no sign of a broken database");

        int asked = 0;
        var many = new HealthAnswers(async stop =>
        {
            Interlocked.Increment(ref asked);
            await Task.Delay(300, stop).ConfigureAwait(false);
            return true;
        }, new HealthLog(), TimeProvider.System);
        DefaultHttpContext[] contexts = [.. Enumerable.Range(0, 40).Select(static _ => MemoryRequest.Make("GET", HealthAnswers.Ready))];
        foreach (DefaultHttpContext context in contexts)
        {
            context.Request.Path = HealthAnswers.Ready;
        }

        await Task.WhenAll(contexts.Select(context => Task.Run(() => many.AnswerAsync(context), cancellationToken))).ConfigureAwait(false);
        Check.True(contexts.All(static context => context.Response.StatusCode == 200), "every asker hears ok");
        Check.Equal(1, asked, "forty askers at once share one database question");
        Check.Equal(1, many.Questions);
    }

    [Test(TimeoutSeconds = 600)]
    private static async Task Shared_lines_are_approved_like_public_routes(CancellationToken cancellationToken)
    {
        string hello = "\n" + RouteCode.Intent + "get \"/hello\" access key StockFeed\nfn hello() -> Text {\n    return \"hello\"\n}\n\nasync fn main() {\n    await serve()\n}\n\nchoice Feed {\n    StockFeed\n}\n";
        string folder = RouteCode.Folder("shared");
        string file = Path.Combine(folder, "main.agni");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), ApprovalKit.ShopProject, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(file, "shared \"item\"\nowned \"notes.person_id\"\n" + hello, cancellationToken).ConfigureAwait(false);
            (string[] Arguments, int Exit, string Shows, int Unapproved)[] rows =
            [
                (["check", "main.agni"], 1, "Every caller of the routes reaches every row of the table item, also rows that belong to other people", 1),
                (["build", "main.agni"], 1, "shared \"item\". Ask a person", 1),
                (["verify", "main.agni"], 1, "'agni contracts main.agni --approve' at a terminal", 1),
                (["test", "main.agni"], 0, string.Empty, 0),
                (["contracts", "main.agni", "--approve"], 1, "error AGNI3896: Approving a shared line needs a person at a terminal", 0),
            ];
            var wrong = new List<string>();
            foreach (var row in rows)
            {
                ProcessResult result = await RouteCode.CliAsync(folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                string shown = result.Output + result.Error;
                if (result.ExitCode != row.Exit || !shown.Contains(row.Shows, StringComparison.Ordinal) || Unapproved(shown) != row.Unapproved)
                {
                    wrong.Add($"{string.Join(' ', row.Arguments)}: exit {result.ExitCode}\n{shown}");
                }
            }

            Check.Equal(string.Empty, string.Join("\n", wrong));
            Check.True(!File.Exists(ApprovalKit.Baseline(folder)), "a refused approval writes no approval file");

            (int exit, string output, string screen) = await ApprovalKit.InProcessAsync(folder, "no\n", cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
            Check.Equal(1, exit, output + screen);
            Check.Contains("error AGNI3896: The shared lines were not approved", screen);
            (exit, output, screen) = await ApprovalKit.InProcessAsync(folder, "yes\n" + ApprovalKit.Person + "\n", cancellationToken, "contracts", "main.agni", "--approve")
                .ConfigureAwait(false);
            Check.Equal(0, exit, output + screen);
            Check.Contains("These shared lines let every caller of the routes reach every row of their tables, also rows that belong to other people:\n"
                + "  shared \"item\": every caller of the routes reaches every row of the table item, also rows that belong to other people\n", screen);
            Check.Contains("Type yes to let every caller of the routes reach every row of these tables", screen);
            Check.DoesNotContain("notes", screen);
            Check.Contains("added shared table item, whose every row every caller of the routes reaches, approved by Pat Reviewer", output);
            string approval = await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false);
            Check.Contains("\"kind\": \"shared table\",\n      \"program\": \"shop\",\n      \"table\": \"item\",\n      \"approvedBy\": \"Pat Reviewer\"", approval);

            (string Change, string Text, int Unapproved)[] changes =
            [
                ("the same line in other capitals", "shared \"Item\"\nowned \"notes.person_id\"\n" + hello, 0),
                ("an owned line given roles", "shared \"item\"\nowned \"notes.person_id\" also read Staff\n" + hello + "\nchoice Role {\n    Staff\n}\n", 0),
                ("an owned line made shared", "shared \"item\"\nshared \"notes\"\n" + hello, 1),
                ("another shared table", "shared \"stock\"\nowned \"notes.person_id\"\n" + hello, 1),
            ];
            foreach (var change in changes)
            {
                await File.WriteAllTextAsync(file, change.Text, cancellationToken).ConfigureAwait(false);
                (int checkExit, string checkOutput, string checkShown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "check", "main.agni").ConfigureAwait(false);
                if (Unapproved(checkOutput + checkShown) != change.Unapproved || checkExit != (change.Unapproved > 0 ? 1 : 0))
                {
                    wrong.Add($"{change.Change}: exit {checkExit}\n{checkOutput}{checkShown}");
                }
            }

            Check.Equal(string.Empty, string.Join("\n", wrong));
            string stock = Path.Combine(folder, "stock.agni");
            await File.WriteAllTextAsync(stock, "shared \"item\"\n\n" + RouteCode.Intent + "pub fn two() -> Int {\n    return 2\n}\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(file, "use stock\n\nowned \"notes.person_id\"\n" + hello, cancellationToken).ConfigureAwait(false);
            (exit, output, screen) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "check", "main.agni").ConfigureAwait(false);
            Check.Equal(1, exit, "a shared line moved to another file is a new line\n" + output + screen);
            Check.Equal(1, Unapproved(output + screen), output + screen);
            File.Delete(stock);
            await File.WriteAllTextAsync(file, "owned \"notes.person_id\"\n" + hello, cancellationToken).ConfigureAwait(false);
            (exit, output, screen) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
            Check.Equal(0, exit, "removing a shared line needs no person at the terminal\n" + output + screen);
            Check.Contains("removed shared table item of the program shop: no shared line of this file names it any more", output);
            Check.DoesNotContain(OpenKind.SharedTable.Name, await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            ApprovalKit.Remove(folder);
        }
    }

    [Test(TimeoutSeconds = 600)]
    private static async Task Imported_packages_and_modules_follow_the_print_and_personal_rules(CancellationToken cancellationToken)
    {
        using var kit = new Groundwork.LabelKit();
        await kit.OpenFeedAsync(cancellationToken).ConfigureAwait(false);
        await kit.PackAsync("shop", RouteCode.Part("packages", "shop.agni"), withLabels: true, cancellationToken).ConfigureAwait(false);
        await kit.PackAsync("other", RouteCode.Part("packages", "other.agni"), withLabels: true, cancellationToken, "\n[packages]\nShop = \"1.0.0\"\n").ConfigureAwait(false);
        await kit.WriteAsync("agni.toml", ApprovalKit.ShopProject + "\n[packages]\nShop = \"1.0.0\"\nother = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        string head = RouteCode.Part("packages", "main.agni");
        const string Route = "INTENT Gives a number.\nget \"/number\" access signed_in\nfn number() -> Int {\n    BODY\n}\n";
        (string Body, string Code, string Says)[] rows =
        [
            ("return shop.quiet(1)", string.Empty, string.Empty),
            ("return shop.loud(1)", "AGNI3897", "calls loud of the package shop, which reaches a 'print'"),
            ("return helper(1)", "AGNI3897", "The route get \"/number\" access signed_in"),
            ("let made = fn(n: Int) -> Int { return shop.loud(n) }\n    return made(1)", "AGNI3897", "loud of the package shop"),
            ("return other.through(1)", "AGNI3897", "through of the package other"),
            ("return shop.make().keep(1)", "AGNI3897", "Shelf.keep of the package shop"),
            ("return shop.Box(size: 1).open()", "AGNI3897", "Box.open of the package shop"),
            ("return shop.Box(size: 1).look()", string.Empty, string.Empty),
            ("log(\"Person\", name: shop.find().name)\n    return 1", "AGNI3938", "'name' is marked personal"),
        ];
        var wrong = new List<string>();
        foreach (var row in rows)
        {
            await kit.WriteAsync("main.agni", head + RouteCode.Kinds + Route.Replace("BODY", row.Body, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            ProcessResult result = await RouteCode.CliAsync(kit.Folder, ["check", "main.agni"], cancellationToken).ConfigureAwait(false);
            string shown = result.Output + result.Error;
            if (row.Code.Length == 0 ? result.ExitCode != 0 : result.ExitCode != 1 || !shown.Contains("error " + row.Code + ":", StringComparison.Ordinal) || !shown.Contains(row.Says, StringComparison.Ordinal))
            {
                wrong.Add(row.Body + ": exit " + result.ExitCode + "\n" + shown);
            }
        }

        Check.Equal(string.Empty, string.Join("\n", wrong));
        foreach (string module in new[] { "people", "guests" })
        {
            await kit.WriteAsync(module + ".agni", RouteCode.Part("packages", module + ".agni"), cancellationToken).ConfigureAwait(false);
        }

        await kit.WriteAsync("main.agni", RouteCode.Part("packages", "personal.agni"), cancellationToken).ConfigureAwait(false);
        ProcessResult ran = await RouteCode.CliAsync(kit.Folder, ["run", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, ran.ExitCode, ran.Output + ran.Error);
        Check.Equal(RouteCode.Part("packages", "shown").TrimEnd().Replace("INTENT ", string.Empty, StringComparison.Ordinal), ran.Output.ReplaceLineEndings("\n").TrimEnd());
    }

    private static async Task<bool> Never(CancellationToken stop)
    {
        await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(false);
        return true;
    }

    private static int Unapproved(string shown) => shown.Split("error AGNI3981:").Length - 1;

    private static async Task<string> RunTextAsync(string source, CancellationToken cancellationToken)
    {
        CheckedFile file = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
        Check.True(!file.HasErrors, RouteCode.Shown(file.AllDiagnostics) + source);
        using var output = new StringWriter();
        Core.CoreRunResult result = await Core.CoreInterpreter.RunMainAsync(Core.CoreLowering.Lower(file), output, null, cancellationToken).ConfigureAwait(false);
        Check.True(result.StopMessage is null, result.ToString());
        return output.ToString().Trim();
    }
}
