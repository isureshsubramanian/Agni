using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Agni.Cli;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class ServeTests
{
    private const string Project = "name = \"served\"\n\n[web]\n";

    private const string Json = "application/json";

    private const string Form = "application/x-www-form-urlencoded";

    private static readonly string[] s_hidden = ["main.agni", "served.agni", "Exception", "System.", ".cs", "requires id", "Missing(id", "5000"];

    [Test]
    private static async Task A_compiled_program_answers_over_a_socket(CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder("served");
        try
        {
            CompileResult result = await AgniCompiler.CompileAsync(RouteCode.Sample("served"), Path.Combine(folder, "served.agni"), Path.Combine(folder, "bin"), RouteCode.Web,
                new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, RouteCode.Root, cancellationToken).ConfigureAwait(false);
            Check.True(result.Succeeded, RouteCode.Shown(result.Diagnostics) + string.Join("\n", result.Problems));
            (string What, string Method, string Path, string? Type, string? Body, int Status, string Shows)[] rows =
            [
                ("one item", "GET", "/items/3", null, null, 200, "{\"name\":\"tea\",\"count\":3}"),
                ("settings without a database", "GET", "/shop", null, null, 200, "\ntea shop"),
                ("text as plain text", "GET", "/greeting/3", null, null, 200, "X-Content-Type-Options: nosniff\n"),
                ("text in a result as plain text", "GET", "/greeting/3", null, null, 200, "\n<b>hello</b> \"3\""),
                ("text answers say so", "GET", "/greeting/3", null, null, 200, "Content-Type: text/plain; charset=utf-8"),
                ("failure of a text route", "GET", "/greeting/7", null, null, 404, "\"type\":\"about:blank#missing\""),
                ("text inside a record stays JSON", "GET", "/people/1", null, null, 200, "{\"id\":1,\"email\":\"ann@example.com\"}"),
                ("failure holding a personal field", "GET", "/people/2", null, null, 404, "\"title\":\"No such person\""),
                ("alive without login", "GET", "/health/live", null, null, 200, "\nok"),
                ("health is plain text", "GET", "/health/live", null, null, 200, "Content-Type: text/plain; charset=utf-8"),
                ("ready without a database", "GET", "/health/ready", null, null, 200, "\nok"),
                ("a list", "GET", "/items", null, null, 200, "[{\"name\":\"tea\",\"count\":1},{\"name\":\"cake\",\"count\":2}]"),
                ("wrong id", "GET", "/items/abc", null, null, 400, "{\"place\":\"id\",\"message\":\"must be a whole number\"}"),
                ("id out of range", "GET", "/items/5000", null, null, 400, "{\"place\":\"id\",\"message\":\"must be from 1 to 1000\"}"),
                ("wrong body", "POST", "/items", Json, "{\"name\":\"x\"}", 400, "{\"place\":\"count\",\"message\":\"is missing\"}"),
                ("missing item", "GET", "/items/7", null, null, 404, "\"type\":\"about:blank#missing\",\"title\":\"Not found\",\"status\":404"),
                ("failure with a status", "GET", "/items/8", null, null, 503, "\"title\":\"Closed for now\""),
                ("a number JSON cannot hold", "GET", "/broken/9007199254740992", null, null, 400, "\"message\":\"must be from -9007199254740991 to 9007199254740991\""),
                ("the same below zero", "GET", "/broken/-9007199254740992", null, null, 400, "\"message\":\"must be from -9007199254740991 to 9007199254740991\""),
                ("unexpected failure", "GET", "/broken/13", null, null, 500, "\"title\":\"Something went wrong\""),
                ("time over", "GET", "/slow", null, null, 503, "about:blank#too-slow"),
                ("another method", "DELETE", "/items/3", null, null, 200, "3"),
                ("created", "POST", "/items", Json, "{\"name\":\"jam\",\"count\":4}", 201, "Location: /items/9"),
                ("nothing", "POST", "/contact", Form, "text=hi+there&stars=5", 204, string.Empty),
                ("fixed word wins", "DELETE", "/items/new", null, null, 405, "Allow: GET, HEAD, OPTIONS"),
            ];
            await using ServedSite site = await ServedSite.StartAsync([result.Files!.ProgramPath], folder, cancellationToken).ConfigureAwait(false);
            Check.Equal("localhost", site.Address.Host);
            var numbers = new List<string>();
            foreach (var row in rows)
            {
                (int status, string shown) = await AskAsync(site.Client, row.Method, row.Path, row.Type, row.Body, null, cancellationToken).ConfigureAwait(false);
                Check.Equal(row.Status, status, row.What + "\n" + shown);
                Check.Contains(row.Shows, shown);
                Check.True(!s_hidden.Any(hidden => shown.Contains(hidden, StringComparison.Ordinal)), row.What + " shows inner text: " + shown);
                if (row.Status == 500)
                {
                    numbers.Add(shown.Split("\"number\":\"")[1].Split('"')[0]);
                }
            }

            Check.Equal(0, await site.StopAsync(cancellationToken).ConfigureAwait(false), site.Errors);
            string[] log = [.. site.Errors.Split('\n').Where(static line => line.Contains("\"kind\":\"request\"", StringComparison.Ordinal))];
            Check.Equal(rows.Count(static row => !row.Path.StartsWith("/health/", StringComparison.Ordinal)), log.Length, site.Errors);
            Check.Contains("\"route\":\"/items/{id}\",\"method\":\"GET\",\"status\":404", site.Errors);
            string[] said = [.. site.Errors.Split('\n').Where(static line => line.Contains("\"kind\":\"log\"", StringComparison.Ordinal))];
            Check.Equal(2, said.Length, site.Errors);
            Check.Contains("\"message\":\"Shop opens\",\"values\":{\"items\":\"2\"}}", said[0]);
            Check.Contains("\"message\":\"Contact message taken\",\"requestNumber\":\"", said[1]);
            Check.Contains("\"route\":\"POST /contact\",\"values\":{\"stars\":\"5\",\"text\":\"hi there\"}}", said[1]);
            string contact = site.Errors.Split('\n').Single(static line => line.Contains("\"route\":\"/contact\"", StringComparison.Ordinal));
            Check.Contains(contact.Split("\"requestNumber\":\"")[1].Split('"')[0], said[1]);
            Check.Contains("Unknown(person: Person(id: 2, email: (personal)))", site.Errors);
            Check.DoesNotContain("ann@example.com", site.Errors);
            Check.Contains("\"number\":\"" + numbers[0] + "\",\"reason\":\"stopped: Agni stopped the program: the caller broke the promise requires id != 13", site.Errors);
            Check.Contains("Missing(id: 7)", site.Errors);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Inputs_follow_the_full_rules(CancellationToken cancellationToken)
    {
        using Compiled program = await RouteCode.CompileAsync("inputs", RouteCode.Sample("served"), cancellationToken).ConfigureAwait(false);
        (string Method, string Path, string? Type, string? Body, string? Who, int Status, string Shows)[] rows =
        [
            ("GET", "/find?word=tea&sort=Newest", null, null, null, 200, "\ntea newest"),
            ("GET", "/find?sort=Cheapest", null, null, null, 200, "\nall cheapest"),
            ("GET", "/find", null, null, null, 200, "\nall any"),
            ("GET", "/find?sort=Big", null, null, null, 400, "{\"place\":\"sort\",\"message\":\"must be one of Newest, Cheapest\"}"),
            ("GET", "/find?word=a&word=b", null, null, null, 400, "{\"place\":\"word\",\"message\":\"is given twice\"}"),
            ("GET", "/days/2026-12-25", null, null, null, 200, "\n2026-12-25"),
            ("GET", "/days/2027-02-29", null, null, null, 400, "{\"place\":\"day\",\"message\":\"must be a real day"),
            ("GET", "/hello", null, null, "ann@example.com", 200, "\nhello ann@example.com"),
            ("GET", "/hello", null, null, "nobody", 400, "{\"place\":\"X-Who\",\"message\":\"must be an email address"),
            ("GET", "/hello", null, null, null, 400, "{\"place\":\"X-Who\",\"message\":\"is missing\"}"),
            ("POST", "/contact", Form, "text=hi&stars=x", null, 400, "{\"place\":\"stars\",\"message\":\"must be a whole number\"}"),
            ("POST", "/contact", Form, "text=hi&stars=9223372036854775807", null, 400, "{\"place\":\"stars\",\"message\":\"must be from -9007199254740991 to 9007199254740991\"}"),
            ("POST", "/contact", Form, "text=hi", null, 400, "{\"place\":\"stars\",\"message\":\"is missing\"}"),
            ("POST", "/contact", Form, "text=a&text=b&stars=1", null, 400, "{\"place\":\"text\",\"message\":\"is given twice\"}"),
            ("POST", "/contact", Json, "{\"text\":\"hi\",\"stars\":1}", null, 415, "about:blank#wrong-type"),
            ("POST", "/items", Json, "nope", null, 400, "\"message\":\"this is not JSON\""),
            ("POST", "/items", Json, "{\"name\":\"x\",\"count\":1,\"price\":2}", null, 400, "{\"place\":\"price\",\"message\":\"this field is not known\"}"),
            ("POST", "/items", Json, "{\"name\":\"x\",\"count\":\"1\"}", null, 400, "{\"place\":\"count\",\"message\":\"must be a whole number\"}"),
            ("GET", "/items/0", null, null, null, 400, "{\"place\":\"id\",\"message\":\"must be from 1 to 1000\"}"),
            ("GET", "/orders/9007199254740991", null, null, null, 200, "9007199254740991 "),
            ("GET", "/orders/9007199254740992", null, null, null, 400, "{\"place\":\"id\",\"message\":\"must be from -9007199254740991 to 9007199254740991\"}"),
            ("GET", "/orders/9223372036854775808", null, null, null, 400, "{\"place\":\"id\",\"message\":\"must be a whole number\"}"),
            ("GET", "/orders/-0", null, null, null, 400, "{\"place\":\"id\",\"message\":\"must be a whole number\"}"),
            ("GET", "/orders/-1", null, null, null, 400, "\"place\":\"id\""),
            ("GET", "/orders/1?most=-9007199254740991", null, null, null, 200, "-9007199254740991"),
            ("GET", "/orders/1?most=-9007199254740992", null, null, null, 400, "{\"place\":\"most\",\"message\":\"must be from -9007199254740991 to 9007199254740991\"}"),
            ("GET", "/orders/1", null, null, "9007199254740991", 200, "9007199254740991"),
            ("GET", "/orders/1", null, null, "9007199254740992", 400, "{\"place\":\"X-Who\",\"message\":\"must be from -9007199254740991 to 9007199254740991\"}"),
            ("GET", "/orders/1", null, null, "-0", 400, "{\"place\":\"X-Who\",\"message\":\"must be a whole number\"}"),
            ("POST", "/items", Json, "{\"name\":\"x\",\"count\":9007199254740991}", null, 201, "9007199254740991"),
            ("POST", "/items", Json, "{\"name\":\"x\",\"count\":9007199254740992}", null, 400, "\"place\":\"count\""),
            ("POST", "/items", Json, "{\"name\":\"x\",\"count\":-0}", null, 201, "\"count\":0"),
            ("OPTIONS", "/items", null, null, null, 204, "Allow: GET, HEAD, POST, OPTIONS"),
            ("GET", "/items/new", null, null, null, 200, "\nnew"),
            ("GET", "/weigh/-2.5e3", null, null, null, 200, "-2500"),
            ("GET", "/weigh/+1", null, null, null, 400, "{\"place\":\"kilos\",\"message\":\"must be a number\"}"),
            ("GET", "/weigh/01", null, null, null, 400, "{\"place\":\"kilos\",\"message\":\"must be a number\"}"),
            ("GET", "/weigh/.5", null, null, null, 400, "{\"place\":\"kilos\",\"message\":\"must be a number\"}"),
            ("GET", "/weigh/1e999", null, null, null, 400, "{\"place\":\"kilos\",\"message\":\"is too large for a Float\"}"),
        ];
        var said = new StringWriter();
        using var log = new MemoryStream();
        var stop = new TaskCompletionSource();
        Task serving = WebSite.ServeAsync(program.Entry, null, null, Here, TextWriter.Synchronized(said), log, stop.Task, cancellationToken);
        while (!said.ToString().Contains("Listening on ", StringComparison.Ordinal) && !serving.IsCompleted)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        using var client = new HttpClient { BaseAddress = new Uri(said.ToString().Trim()["Listening on ".Length..]) };
        foreach (var row in rows)
        {
            (int status, string shown) = await AskAsync(client, row.Method, row.Path, row.Type, row.Body, row.Who, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Status, status, row.Method + " " + row.Path + "\n" + shown);
            Check.Contains(row.Shows, shown);
            Check.True(!shown.Contains("Access-Control", StringComparison.Ordinal), "no other site gets permission");
        }

        stop.TrySetResult();
        await serving.ConfigureAwait(false);
        string[] lines = [.. Encoding.UTF8.GetString(log.ToArray()).Split('\n').Where(static line => line.Contains("\"kind\":\"request\"", StringComparison.Ordinal))];
        Check.Equal(rows.Length, lines.Length, string.Join("\n", lines));
        string four = ServedSite.FreeAddress();
        string six = Socket.OSSupportsIPv6 ? "[::1]:" + new Uri("http://" + ServedSite.FreeAddress()).Port : string.Empty;
        string port = four[four.LastIndexOf(':')..];
        (string Names, string Connect, string Host, int Status)[] hosts =
        [
            ("", four, four, 200), ("", four, "localhost" + port, 200), ("", six, six, 200), ("", six, "localhost" + port, 200),
            ("", four, six, 400), ("", six, four, 400), ("", four, "127.0.0.1", 400), ("", four, "127.0.0.1:1", 400), ("", four, "127.1" + port, 400),
            ("", four, "127.0.0.2" + port, 400), ("", four, "0.0.0.0" + port, 400), ("", four, "evil.example" + port, 400), ("", four, "127.0.0.1.evil.example" + port, 400),
            ("shop.example.com", four, "shop.example.com", 200), ("shop.example.com", four, four, 400), ("localhost", four, four, 400),
        ];
        foreach (var site in hosts.Where(static row => row.Connect.Length > 0 && row.Host.Length > 0).GroupBy(static row => row.Names))
        {
            var given = new Dictionary<string, string> { [WebSettingNames.SiteNames] = site.Key, [WebSettingNames.Listen] = six.Length > 0 ? four + "," + six : four };
            using var quiet = new MemoryStream();
            using var shown = new StringWriter();
            var ended = new TaskCompletionSource();
            Task running = WebSite.ServeAsync(program.Entry, null, null, log => WebSettings.Read(log, [], given.GetValueOrDefault).Settings!, TextWriter.Synchronized(shown), quiet, ended.Task, cancellationToken);
            while (!shown.ToString().Contains("Listening on ", StringComparison.Ordinal) && !running.IsCompleted)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }

            foreach (var row in site)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "http://" + row.Connect + "/items/3");
                request.Headers.Host = row.Host;
                using HttpResponseMessage answer = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                Check.Equal(row.Status, (int)answer.StatusCode, site.Key + " " + row);
            }

            ended.TrySetResult();
            await running.ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task The_server_starts_clearly_and_stays_free(CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder("start");
        try
        {
            string empty = await ProgramAsync(folder, "empty", "async fn main() {\n    await serve()\n}\n", cancellationToken).ConfigureAwait(false);
            string served = await ProgramAsync(folder, "served", RouteCode.Sample("served"), cancellationToken).ConfigureAwait(false);
            await using ServedSite none = await ServedSite.StartAsync([empty], folder, cancellationToken).ConfigureAwait(false);
            (int status, string shown) = await AskAsync(none.Client, "GET", "/items", null, null, null, cancellationToken).ConfigureAwait(false);
            Check.Equal(404, status, "a program without routes answers\n" + shown);

            ProcessResult second = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [served], folder,
                new Dictionary<string, string?> { ["WEB_LISTEN"] = "127.0.0.1:" + none.Address.Port, ["TMPDIR"] = folder }, cancellationToken).ConfigureAwait(false);
            Check.Equal(70, second.ExitCode, second.Error);
            Check.Contains("another program already uses", second.Error);
            Check.Contains("127.0.0.1:" + none.Address.Port, second.Error);
            Check.True(!second.Error.Contains("Exception", StringComparison.Ordinal) && !second.Error.Contains("   at ", StringComparison.Ordinal), "the address in use shows .NET text: " + second.Error);

            await using ServedSite site = await ServedSite.StartAsync([served], folder, cancellationToken).ConfigureAwait(false);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Task<(int Status, string Shown)>[] endless = [.. Enumerable.Range(0, 45).Select(_ => AskAsync(site.Client, "GET", "/burn", null, null, null, cancellationToken))];
            foreach ((int Status, string Shown) answer in await Task.WhenAll(endless).ConfigureAwait(false))
            {
                Check.Equal(503, answer.Status, answer.Shown);
            }

            Check.True(clock.Elapsed < TimeSpan.FromSeconds(8), "45 endless requests of one second held the server for " + clock.Elapsed);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Agni_run_serves_until_ctrl_c_and_agni_test_never_serves(CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder("run");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), Project, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), RouteCode.Sample("served"), cancellationToken).ConfigureAwait(false);
            await ApprovalKit.ApproveAsync(folder, "main.agni", cancellationToken).ConfigureAwait(false);
            (string[] Arguments, int Exit, string Shows)[] rows =
            [
                (["check", "main.agni"], 0, "no errors"),
                (["verify", "main.agni"], 0, "broken"),
                (["test", "main.agni"], 0, "1 passed"),
            ];
            foreach (var row in rows)
            {
                ProcessResult ran = await RouteCode.CliAsync(folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                Check.Equal(row.Exit, ran.ExitCode, string.Join(' ', row.Arguments) + "\n" + ran.Output + ran.Error);
                Check.Contains(row.Shows, ran.Output + ran.Error);
                Check.True(!(ran.Output + ran.Error).Contains("Listening on", StringComparison.Ordinal), string.Join(' ', row.Arguments) + " started the server");
            }

            foreach (string signal in (string[])["INT", "TERM"])
            {
                await using ServedSite site = await ServedSite.StartAsync([typeof(ProjectFileReader).Assembly.Location, "run", "main.agni"], folder, cancellationToken).ConfigureAwait(false);
                (int status, string shown) = await AskAsync(site.Client, "GET", "/items/3", null, null, null, cancellationToken).ConfigureAwait(false);
                Check.Equal(200, status, shown);
                Check.Equal(0, await site.StopAsync(cancellationToken, signal).ConfigureAwait(false), signal + "\n" + site.Errors);
                Check.Contains("\"route\":\"/items/{id}\"", site.Errors);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Wrong_settings_are_told_in_one_report_before_the_server_starts(CancellationToken cancellationToken)
    {
        const string Stopped = ProgramStop.Prefix + SettingsReport.Heading + " at main.agni:";
        (string Part, string Name, string Port, string Listen, int Exit, string Names)[] rows =
        [
            ("unwrapped", "", "0", "0.0.0.0:80", ProgramStop.ExitCode, "SHX_NAME SHX_PORT WEB_SITE_NAMES WEB_CERTIFICATE WEB_CERTIFICATE_KEY"),
            ("unwrapped", "", "80", "", ProgramStop.ExitCode, "SHX_NAME"),
            ("unwrapped", "Tea", "80", "localhost:80", ProgramStop.ExitCode, "WEB_LISTEN"),
            ("handled", "", "80", "localhost:80", 0, "SHX_NAME"),
            ("handled", "Tea", "80", "localhost:80", ProgramStop.ExitCode, "WEB_LISTEN"),
        ];
        string folder = RouteCode.Folder("settings");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), Project, cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                string source = RouteCode.Part("shop-settings", "shared") + RouteCode.Part("shop-settings", row.Part);
                await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), source, cancellationToken).ConfigureAwait(false);
                await ApprovalKit.ApproveAsync(folder, "main.agni", cancellationToken).ConfigureAwait(false);
                var machine = new Dictionary<string, string> { ["SHX_NAME"] = row.Name, ["SHX_PORT"] = row.Port, ["WEB_LISTEN"] = row.Listen };
                (int exit, string shown) = await ApprovalKit.PipedAsync(folder, ["run", "main.agni"], string.Empty, machine, cancellationToken).ConfigureAwait(false);
                Check.Equal(row.Exit, exit, shown);
                Check.Equal(row.Exit == 0 ? 0 : 1, shown.Split(Stopped).Length - 1, shown);
                Check.Equal(row.Names, string.Join(" ", shown.Split('\n').Where(static line => line.Contains(": wanted ", StringComparison.Ordinal)).Select(static line => line.Trim().Split(':')[0])), shown);
                Check.DoesNotContain("Listening on", shown);
            }

            using var held = new TcpListener(IPAddress.Loopback, 0);
            held.Start();
            string taken = held.LocalEndpoint.ToString()!;
            foreach ((string listen, string says) in new[] { (taken, "another program already uses " + taken), ("192.0.2.1:9000", "this machine does not have the address of 192.0.2.1:9000") })
            {
                var machine = new Dictionary<string, string> { ["SHX_NAME"] = "Tea", ["SHX_PORT"] = "80", ["WEB_LISTEN"] = listen, ["WEB_SITE_NAMES"] = "shop.example.com", ["WEB_TRUSTED_PROXIES"] = "10.0.0.5" };
                (int exit, string shown) = await ApprovalKit.PipedAsync(folder, ["run", "main.agni"], string.Empty, machine, cancellationToken).ConfigureAwait(false);
                Check.Equal(ProgramStop.ExitCode, exit, shown);
                string line = shown.Split('\n').Single(static line => line.StartsWith(ProgramStop.Prefix, StringComparison.Ordinal));
                Check.Contains(says, line);
                Check.Contains("set WEB_LISTEN", line);
                Check.True(!shown.Contains("Exception", StringComparison.Ordinal) && !shown.Contains("   at ", StringComparison.Ordinal), shown);
            }
        }
        finally
        {
            ApprovalKit.Remove(folder);
        }
    }

    [Test]
    private static async Task Serve_is_checked(CancellationToken cancellationToken)
    {
        const string Db = "async fn main() {\n    match await open_database() {\n        Ok(db) => await serve(db)\n        Err(_) => print(\"no database\")\n    }\n}\n";
        (string Code, string Source, bool Web, string Says)[] rows =
        [
            ("AGNI3930", "async fn main() {\n    await serve()\n}\n", false, "[web]"),
            ("AGNI3931", RouteCode.Intent + "pub async fn start() {\n    await serve()\n}\n\nasync fn main() {\n    await start()\n}\n", true, "main"),
            ("AGNI3932", "async fn main() {\n    await serve()\n    await serve()\n}\n", true, "already"),
            ("AGNI3933", "async fn main() {\n    await serve(5)\n}\n", true, "Database"),
            ("AGNI3933", "async fn main() {\n    let item = Item(name: \"tea\")\n    await serve(item, item)\n}\n", true, "Database"),
            ("AGNI3934", RouteCode.Intent + "get \"/items\" access public\nasync fn items(db: Database) -> Int {\n    return 1\n}\n\nasync fn main() {\n    await serve(Item(name: \"tea\"))\n}\n", true, "serve(db, settings)"),
            (string.Empty, RouteCode.Intent + "get \"/items\" access public\nfn items(shop: Item) -> Text {\n    return shop.name\n}\n\nasync fn main() {\n    await serve(Item(name: \"tea\"))\n}\n", true, string.Empty),
            ("AGNI3934", RouteCode.Intent + "get \"/items\" access public\nasync fn items(db: Database) -> Int {\n    return 1\n}\n\nasync fn main() {\n    await serve()\n}\n", true, "items"),
            (string.Empty, "fn serve() -> Int {\n    return 1\n}\n\nfn main() {\n    print(\"{serve()}\")\n}\n", false, string.Empty),
            (string.Empty, "fn serve() -> Int {\n    return 1\n}\n\nfn main() {\n    print(\"{serve()}\")\n}\n", true, string.Empty),
            (string.Empty, RouteCode.Intent + "get \"/items\" access public\nasync fn items(db: Database) -> Int {\n    return 1\n}\n\n" + Db, true, string.Empty),
        ];
        foreach (var row in rows)
        {
            CheckedFile file = await RouteCode.CheckAsync(RouteCode.Kinds + row.Source, cancellationToken, row.Web).ConfigureAwait(false);
            string[] errors = [.. RouteCode.Errors(file.AllDiagnostics).Where(static code => code.StartsWith("AGNI393", StringComparison.Ordinal))];
            Check.Equal(row.Code, string.Join(",", errors), row.Source + "\n" + RouteCode.Shown(file.AllDiagnostics));
            if (row.Code.Length > 0)
            {
                Check.Contains(row.Says, file.AllDiagnostics.First(d => d.Code == row.Code).Message);
            }
        }
    }

    [Test]
    private static async Task Route_answers_are_checked(CancellationToken cancellationToken)
    {
        const string Failures = "choice Trouble {\n    Gone status 404 \"Gone\"\n}\n\nchoice Plain {\n    Odd\n}\n\nkeeper Counter {\n    var count: Int\n}\n\npub record Login {\n    key: Secret\n}\n\n";
        (string Code, string Answer, string Body, string Says)[] rows =
        [
            ("AGNI3935", "Item?", "    return None", ".or_err"),
            ("AGNI3935", "fn(Int) -> Int", "    return fn(x: Int) -> Int { return x }", "function"),
            ("AGNI3935", "Login", "    return Login(key: test_secret(\"k\"))", "Secret"),
            ("AGNI3935", "Counter", "    return Counter(count: 1)", "keeper"),
            ("AGNI3935", "Created<Result<Item, Trouble>>", "    return Created(body: Ok(Item(name: \"tea\")), at: \"/items/1\")", "one answer"),
            ("AGNI3936", "Result<Item, Plain>", "    return Err(Odd)", "Odd"),
            ("AGNI3936", "Result<Item, Text>", "    return Err(\"no\")", "Text"),
            (string.Empty, "Result<Created<Item>, Trouble>", "    return Err(Gone)", string.Empty),
            (string.Empty, "Created<Item>", "    return Created(body: Item(name: \"tea\"), at: \"/items/1\")", string.Empty),
            (string.Empty, "List<Item>", "    return []", string.Empty),
        ];
        foreach (var row in rows)
        {
            string source = RouteCode.Kinds + Failures + RouteCode.Intent + "get \"/items\" access public\nfn items() -> " + row.Answer + " {\n" + row.Body + "\n}\n";
            CheckedFile file = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
            string[] errors = [.. RouteCode.Errors(file.AllDiagnostics).Where(static code => code is "AGNI3935" or "AGNI3936").Distinct()];
            Check.Equal(row.Code, string.Join(",", errors), row.Answer + "\n" + RouteCode.Shown(file.AllDiagnostics));
            if (row.Code.Length > 0)
            {
                Check.Contains(row.Says, file.AllDiagnostics.First(d => d.Code == row.Code).Message);
            }
        }
    }

    private static WebServerSettings Here(IRequestLog log) =>
        new() { SiteNames = [WebSettingNames.ThisComputerName], Log = log, Endpoints = [new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0))] };

    private static async Task<string> ProgramAsync(string folder, string name, string source, CancellationToken cancellationToken)
    {
        CompileResult result = await AgniCompiler.CompileAsync(source, Path.Combine(folder, name + ".agni"), Path.Combine(folder, name), RouteCode.Web,
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, RouteCode.Root, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, RouteCode.Shown(result.Diagnostics) + string.Join("\n", result.Problems));
        return result.Files!.ProgramPath;
    }

    private static async Task<(int Status, string Shown)> AskAsync(HttpClient client, string method, string path, string? type, string? body, string? who, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(type!) { CharSet = "utf-8" };
        }

        if (who is not null)
        {
            request.Headers.Add("X-Who", who);
        }

        using HttpResponseMessage answer = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var shown = new StringBuilder();
        foreach (KeyValuePair<string, IEnumerable<string>> header in answer.Headers.Concat(answer.Content.Headers))
        {
            shown.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append('\n');
        }

        shown.Append(await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return ((int)answer.StatusCode, shown.ToString());
    }
}
