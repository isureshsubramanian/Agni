using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Web.Access;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.WebTesting;

internal static partial class WebTestTests
{
    private const string JsonType = "application/json";

    private const string FormType = "application/x-www-form-urlencoded";

    private const string Server = "let shop = await test_server(settings_for_tests())\n    ";

    private const string Ann = Server + "let ann = shop.visitor(\"ann@example.com\")\n    ";

    [Test(TimeoutSeconds = 240)]
    private static async Task The_tests_of_a_shop_run_in_memory(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("shop", WebTestKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        (int code, string output) = await WebTestKit.ToolAsync(cancellationToken, "test", kit.Main).ConfigureAwait(false);
        Check.Equal(1, code, output);
        Check.True(output.Contains("7 passed, 4 failed, 11 total", StringComparison.Ordinal), output);
        (string Test, string Says)[] rows =
        [
            ("an unpretended site fails the test", "the program called https://rates.example.com in a test, and a test never calls another site."),
            ("an unpretended site fails the test", "shop.pretend(\"https://rates.example.com\", \"\\{}\") at main.agni:"),
            ("a message without its site fails the test", "the program called https://mail.example.com in a test"),
            ("a route never sees the machine's settings", "a route read the machine\\u0027s settings in a test"),
            ("a wrong answer fails with its log", "requires id != 13 of broken"),
            ("a wrong answer fails with its log", "assert failed in answer.status == 200"),
        ];
        foreach ((string test, string says) in rows)
        {
            string part = output[output.IndexOf("FAIL  " + test, StringComparison.Ordinal)..];
            int next = part.IndexOf("\nFAIL", StringComparison.Ordinal);
            Check.True((next < 0 ? part : part[..next]).Contains(says, StringComparison.Ordinal), says + "\n" + part);
        }
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task Memory_and_kestrel_give_equal_answers(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("both", WebTestKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        TestBuild build = await kit.BuildTestsAsync(cancellationToken).ConfigureAwait(false);
        Type entry = System.Reflection.Assembly.LoadFrom(build.Files!.ProgramPath).GetTypes().Single(static type => type.Name == WebSite.EntryName);
        object settings = Activator.CreateInstance(entry.Assembly.GetTypes().Single(static type => type.Name == "ShopSettings"), "stand-in-key", "shop")!;
        await using var memory = new WebTestServer(entry, null, settings, new MemoryStream());
        await using RealServer real = await RealServer.StartAsync(entry, settings, cancellationToken).ConfigureAwait(false);
        (string Who, string Email, string[] Roles, bool Fresh)[] people =
        [
            ("ann", "ann@example.com", [], false),
            ("sue", "sue@example.com", ["Staff"], false),
            ("late", "max@example.com", ["Manager"], false),
            ("max", "eve@example.com", ["Manager"], true),
        ];
        var visitors = new Dictionary<string, WebTestVisitor> { [string.Empty] = memory.Visit() };
        foreach ((string who, string email, string[] roles, bool fresh) in people)
        {
            WebTestVisitor visitor = visitors[who] = memory.Visit();
            memory.SignIn(new WebTestPerson(visitor, email, roles, fresh, new SourceLocation("main.agni", 1, 1)));
            await real.SignInAsync(who, email, roles, fresh, cancellationToken).ConfigureAwait(false);
        }

        const string Good = "{\"item_id\": 1, \"quantity\": 2, \"deliver_on\": \"2027-03-01\"}";
        (string Who, string Method, string Address, string? Type, string Body, int Status)[] rows =
        [
            ("ann", "GET", "/orders/7", null, "", 200),
            ("ann", "GET", "/orders/8", null, "", 404),
            ("sue", "GET", "/orders/8", null, "", 200),
            ("", "GET", "/orders/7", null, "", 401),
            ("ann", "GET", "/orders/seven", null, "", 400),
            ("ann", "GET", "/orders/7?more=1", null, "", 200),
            ("ann", "GET", "/nothing", null, "", 404),
            ("ann", "PUT", "/orders/7", null, "", 405),
            ("ann", "POST", "/orders", JsonType, Good, 201),
            ("ann", "POST", "/orders", JsonType, "{\"item_id\": 1, \"quantity\": 1001, \"deliver_on\": \"2027-03-01\"}", 400),
            ("ann", "POST", "/orders", JsonType, "{\"item_id\": 1}", 400),
            ("ann", "POST", "/orders", JsonType, "{\"item_id\": 1, \"more\": 2}", 400),
            ("ann", "POST", "/orders", JsonType, "{", 400),
            ("ann", "POST", "/orders", JsonType, "", 400),
            ("ann", "POST", "/orders", FormType, "item_id=1", 415),
            ("ann", "POST", "/orders", JsonType, "\"" + new string('a', 1_100_000) + "\"", 413),
            ("", "POST", "/orders", JsonType, Good, 401),
            ("sue", "DELETE", "/orders/8", null, "", 403),
            ("late", "DELETE", "/orders/8", null, "", 403),
            ("max", "DELETE", "/orders/8", null, "", 200),
            ("", "POST", "/guests", FormType, "name=Zo%C3%AB+%26+co&stars=3", 200),
            ("", "POST", "/guests", FormType, "name=Al&stars=many", 400),
            ("", "GET", "/broken/13", null, "", 500),
            ("", "GET", "/price/1", null, "", 400),
            ("ann", "GET", "/account/me", null, "", 200),
            ("", "GET", "/account/me", null, "", 401),
            ("ann", "GET", "/account/people", null, "", 403),
            ("max", "GET", "/account/people", null, "", 200),
            ("", "POST", "/account/sign-in", JsonType, "{\"email\": \"ann@example.com\"}", 400),
            ("ann", "HEAD", "/orders/7", null, "", 200),
            ("ann", "HEAD", "/orders/8", null, "", 404),
            ("ann", "OPTIONS", "/orders/7", null, "", 204),
            ("ann", "TRACE", "/orders/7", null, "", 405),
            ("", "GET", "/", null, "", 404),
            ("", "GET", "/health/live", null, "", 404),
            ("ann", "GET", "/orders/7?more=%0a", null, "", 200),
            ("", "GET", "/price/1?currency=%zz", null, "", 400),
            ("", "GET", "/broken/%2e%2e", null, "", 400),
            ("", "GET", "/broken/../orders/7", null, "", 400),
            ("", "GET", "/broken/1?" + string.Join("&", Enumerable.Range(0, 101)), null, "", 400),
            ("", "POST", "/guests", FormType + "; charset=latin1", "name=a&stars=1", 415),
            ("", "POST", "/guests", FormType, "name=%FF&stars=1", 400),
            ("", "POST", "/guests", FormType, "name=" + new string('a', 70_000) + "&stars=1", 200),
            ("ann", "GET", "/orders/7", JsonType, "{}", 400),
            ("ann", "GET", "/orders/7?more=" + new string('a', 8162), null, "", 200),
            ("ann", "GET", "/orders/7?more=" + new string('a', 8163), null, "", 414),
            ("ann", "GET", "/orders/7?more=" + new string('a', 8200), null, "", 414),
            ("ann", "POST", "/account/sign-out", null, "", 204),
            ("ann", "GET", "/orders/7", null, "", 401),
        ];
        foreach ((string who, string method, string address, string? type, string body, int status) in rows)
        {
            string name = who + " " + method + " " + address + " " + body[..Math.Min(body.Length, 40)];
            string inMemory = await memory.SendAsync(visitors[who], method, address, type, body, new SourceLocation("main.agni", 1, 1), cancellationToken).ConfigureAwait(false);
            string shown = Shown((int)WebTestAnswer.StatusOf(inMemory), WebTestAnswer.HeadersOf(inMemory).Split('\n', StringSplitOptions.RemoveEmptyEntries), WebTestAnswer.TextOf(inMemory));
            (int answered, string[] headers, string text) = await real.SendAsync(who, method, address, type, body, cancellationToken).ConfigureAwait(false);
            Check.Equal(Shown(answered, headers, text), shown, name);
            Check.Equal(status, answered, name + "\n" + shown);
        }
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task The_test_database_is_used_and_stays_clean(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("notes", WebTestKit.Sample("notes"), cancellationToken).ConfigureAwait(false);
        await kit.CreateDatabaseAsync(cancellationToken).ConfigureAwait(false);
        TestBuild build = await kit.BuildTestsAsync(cancellationToken).ConfigureAwait(false);
        string[] answers = await kit.RunTestsAsync(build, cancellationToken).ConfigureAwait(false);
        Check.Equal(
            """
            a person sees only their own notes: passed, 2 changes by 2 people, 0 unknown
            each test starts clean: passed, 1 changes by 1 people, 0 unknown
            two servers share the database of the test and nothing else: passed, 1 changes by 1 people, 0 unknown
            the message function runs with the test database: passed, 1 changes by 1 people, 1 unknown
            a real person has the same number in both: passed, no change
            """.ReplaceLineEndings("\n"),
            string.Join("\n", build.TestNames.Zip(answers, static (name, answer) => name + ": " + answer)));
        foreach ((string table, long rows) in new[] { ("agni_people", 1L), ("notes", 1L), ("outbox", 0L), ("agni_changes", 0L) })
        {
            Check.Equal(rows, await RealSqlite.CountAsync(kit.Database, "select count(*) from " + table, cancellationToken).ConfigureAwait(false), table);
        }

        await ApprovalKit.ApproveAsync(kit.Folder, "main.agni", cancellationToken).ConfigureAwait(false);
        (int code, string output) = await WebTestKit.ToolAsync(cancellationToken, "test", kit.Main).ConfigureAwait(false);
        Check.Equal(1, code, output);
        Check.True(output.Contains("the test database did not open: Set DATABASE_TEST_URL to a separate test database.", StringComparison.Ordinal), output);
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task The_finished_program_holds_nothing_of_it(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("built", WebTestKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        TestBuild tests = await kit.BuildTestsAsync(cancellationToken).ConfigureAwait(false);
        HashSet<string> inTests = Names(tests.Files!.ProgramPath);
        string bin = Path.Combine(kit.Folder, "bin");
        byte[] secret = Encoding.Unicode.GetBytes("stand-in-key");
        Check.True(File.Exists(Path.Combine(bin, "Agni.Web.Testing.dll")), "the test program has the test server beside it");
        Check.True((await File.ReadAllBytesAsync(tests.Files.ProgramPath, cancellationToken).ConfigureAwait(false)).AsSpan().IndexOf(secret) >= 0, "the test program holds the stand-in secret");
        Directory.Delete(bin, recursive: true);
        await ApprovalKit.ApproveAsync(kit.Folder, "main.agni", cancellationToken).ConfigureAwait(false);
        (int code, string output) = await WebTestKit.ToolAsync(cancellationToken, "build", kit.Main).ConfigureAwait(false);
        Check.Equal(0, code, output);
        Check.True(!File.Exists(Path.Combine(bin, "Agni.Web.Testing.dll")), "the finished program has the test server beside it");
        Check.True((await File.ReadAllBytesAsync(Path.Combine(bin, "main.dll"), cancellationToken).ConfigureAwait(false)).AsSpan().IndexOf(secret) < 0, "the finished program holds the stand-in secret");
        HashSet<string> built = [.. Names(Path.Combine(bin, "main.dll")), .. Names(Path.Combine(bin, "Agni.Web.dll"))];
        foreach (string name in new[] { "WebTests", "WebTestAnswer", "Test$TestServer", "Test$Visitor", "Test$TestAnswer", "Test$TestProblem", "started", "settings_for_tests" })
        {
            Check.True(inTests.Contains(name), "the test program holds " + name);
            Check.True(!built.Any(found => found.Contains(name, StringComparison.Ordinal)), "the finished program holds " + name);
        }

        Check.True(built.Contains("place_order"), "the finished program holds its routes");
    }

    [Test]
    private static async Task Mistakes_are_explained(CancellationToken cancellationToken)
    {
        string source = WebTestKit.Sample("shop");
        source = source[..source.IndexOf("test \"", StringComparison.Ordinal)];
        (string Body, string Code, string Says)[] rows =
        [
            ("let shop = test_server(settings_for_tests())", "AGNI2700", "await test_server(...)"),
            (Ann + "let a = ann.send(link get_order(id: 1))", "AGNI2700", "await send(...)"),
            ("let shop = await test_server()", "AGNI4052", "test_server(ShopSettings(...))"),
            ("let shop = await test_server(Rate(rate: 1.0))", "AGNI4052", "but this is Rate"),
            ("let shop = await test_server(3)", "AGNI4052", "not an Int"),
            (Server + "let b = shop.visitor()", "AGNI4053", "by email address"),
            (Server + "let b = shop.visitor(\"b@example.com\", name: 3)", "AGNI4053", "no 'name:'"),
            (Server + "let b = shop.visitor(\"b@example.com\", fresh: 3)", "AGNI4053", "true or false"),
            (Server + "let b = shop.stranger(3)", "AGNI4053", "not signed in"),
            (Server + "let b = shop.visitor(\"b@example.com\", device: true)", "AGNI4054", "not available yet"),
            (Server + "let b = shop.visitor(\"b@example.com\", roles: \"Staff\")", "AGNI4055", "This is a Text"),
            (Server + "let b = shop.visitor(\"b@example.com\", roles: Staff)", "AGNI4055", "roles: [Staff]"),
            (Server + "let b = shop.visitor(\"b@example.com\", roles: [Down])", "AGNI3940", "cases of Role"),
            (Ann + "let a = await ann.send(\"/orders/1\")", "AGNI4057", "link get_order(id: 1)"),
            (Ann + "let a = await ann.post(link place_order())", "AGNI4057", "no 'post'"),
            (Ann + "let a = await ann.send(link get_order(id: 1), body: 3)", "AGNI4058", "asks for no body"),
            (Ann + "let a = await ann.send(link place_order())", "AGNI4058", "of the type NewOrder"),
            (Ann + "let a = await ann.send(link place_order(), body: Rate(rate: 1.0))", "AGNI4058", "but this is Rate"),
            (Server + "shop.pretend(\"https://other.example.com\", \"\")", "AGNI4059", "calls = \"https://rates.example.com, https://mail.example.com, https://other.example.com\""),
            (Server + "shop.pretend(\"https://rates.example.com/latest\", \"\")", "AGNI4059", "without a path"),
            (Ann + "let (a, b) = await parallel { ann.send(link get_order(id: 1)), ann.send(link get_order(id: 1)) }", "AGNI4060", "step of its own"),
            (Ann + "let a = await ann.send(link get_order(id: 1))\n    let b = a.read()", "AGNI4061", "let order: Order"),
            (Ann + "let a = await ann.send(link get_order(id: 1))\n    assert a.body == \"\"", "AGNI4061", "fields status and text"),
            ("let a = TestServer()", "AGNI4062", "await test_server()"),
        ];
        foreach ((string body, string code, string says) in rows)
        {
            string[] errors = await WebTestKit.ErrorsAsync(source + "test \"x\" {\n    " + body + "\n}\n", web: true, cancellationToken).ConfigureAwait(false);
            Check.True(errors.Length > 0 && errors.All(error => error.StartsWith(code, StringComparison.Ordinal) && error.Contains(says, StringComparison.Ordinal)), body + "\n" + string.Join("\n", errors));
        }

        (string Source, bool Web, string Code)[] programs =
        [
            ("test \"x\" {\n    let shop = await test_server()\n}\n", false, "AGNI4050"),
            ("async fn main() {\n    let shop = await test_server()\n}\n", true, "AGNI4051"),
            ("async fn main() {\n    await help()\n}\n\nasync fn help() {\n    let shop = await test_server()\n    let who = shop.stranger()\n}\n", true, "AGNI4051"),
            ("fn main() {\n    let none: Visitor? = None\n}\n", true, "AGNI4051"),
            ("test \"x\" {\n    let shop = await test_server()\n    let ann = shop.visitor(\"ann@example.com\")\n}\n", true, "AGNI4056"),
            ("test \"x\" {\n    let shop = await test_server()\n    let me = await shop.stranger().send(\"/account/me\")\n}\n", true, "AGNI4057"),
            ("fn test_server() -> Int {\n    return 3\n}\n\nrecord TestAnswer {\n    status: Int\n}\n\nfn main() {\n    print(\"{TestAnswer(status: test_server()).status}\")\n}\n", true, ""),
        ];
        foreach ((string program, bool web, string code) in programs)
        {
            string[] errors = await WebTestKit.ErrorsAsync(program, web, cancellationToken).ConfigureAwait(false);
            Check.True(code.Length == 0 ? errors.Length == 0 : errors.Length > 0 && errors.All(error => error.StartsWith(code, StringComparison.Ordinal)), program + "\n" + string.Join("\n", errors));
        }
    }

    [Test(TimeoutSeconds = 240)]
    private static async Task Proofs_and_generated_tests_leave_it_alone(CancellationToken cancellationToken)
    {
        using WebTestKit kit = await WebTestKit.OpenAsync("proof", WebTestKit.Sample("proof"), cancellationToken).ConfigureAwait(false);
        (_, string verified) = await WebTestKit.ToolAsync(cancellationToken, "verify", kit.Main).ConfigureAwait(false);
        (_, string generated) = await WebTestKit.ToolAsync(cancellationToken, "test", "--generated", kit.Main).ConfigureAwait(false);
        foreach (string name in new[] { "same_twice", "same_through", "asks", "asks_twice", "read_twice" })
        {
            Check.True(Regex.IsMatch(verified, "^not sure +" + name + " ", RegexOptions.Multiline), name + "\n" + verified);
            Check.True(generated.Contains("NOT TESTED  " + name + ": it runs the web program", StringComparison.Ordinal), name + "\n" + generated);
        }

        Check.True(Regex.IsMatch(verified, "^Proved +plain ", RegexOptions.Multiline), verified);
        Check.True(Regex.IsMatch(generated, "^TESTED +plain ", RegexOptions.Multiline), generated);
    }

    [Test]
    private static async Task The_guide_example_compiles_and_keeps_its_form(CancellationToken cancellationToken)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        string guide = (await File.ReadAllTextAsync(Path.Combine(root, "skills", "agni", "WEB.md"), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        string section = guide[guide.IndexOf("\n## Test the web program\n", StringComparison.Ordinal)..];
        const string Fence = "```agni\n";
        int start = section.IndexOf(Fence, StringComparison.Ordinal) + Fence.Length;
        string example = section[start..section.IndexOf("```", start, StringComparison.Ordinal)];
        Check.Equal(string.Empty, string.Join("\n", await WebTestKit.ErrorsAsync(example, web: true, cancellationToken).ConfigureAwait(false)));
        foreach (string source in new[] { example, WebTestKit.Sample("shop"), WebTestKit.Sample("notes"), WebTestKit.Sample("proof") })
        {
            using WebTestKit kit = await WebTestKit.OpenAsync("form", source, cancellationToken).ConfigureAwait(false);
            (int code, string output) = await WebTestKit.ToolAsync(cancellationToken, "fmt", kit.Main).ConfigureAwait(false);
            Check.Equal(0, code, output);
            Check.Equal(source, (await File.ReadAllTextAsync(kit.Main, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n"));
            if (ReferenceEquals(source, example))
            {
                (code, output) = await WebTestKit.ToolAsync(cancellationToken, "test", kit.Main).ConfigureAwait(false);
                Check.True(code == 0 && output.Contains("2 passed, 0 failed", StringComparison.Ordinal), output);
            }
        }
    }

    private static HashSet<string> Names(string path)
    {
        using var file = new PEReader(File.OpenRead(path));
        MetadataReader reader = file.GetMetadataReader();
        return
        [
            .. reader.TypeDefinitions.Select(handle => reader.GetString(reader.GetTypeDefinition(handle).Name)),
            .. reader.TypeReferences.Select(handle => reader.GetString(reader.GetTypeReference(handle).Name)),
            .. reader.MethodDefinitions.Select(handle => reader.GetString(reader.GetMethodDefinition(handle).Name)),
            .. reader.MemberReferences.Select(handle => reader.GetString(reader.GetMemberReference(handle).Name)),
        ];
    }

    private static string Shown(int status, IEnumerable<string> headers, string text)
    {
        IEnumerable<string> kept = headers.Select(static header => header.Replace(": ", ":", StringComparison.Ordinal))
            .Where(static header => !header.StartsWith("Date:", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase);
        return status + "\n" + string.Join("\n", kept) + "\n" + RequestNumber().Replace(PersonId().Replace(text, "\"person\":\"\""), "\"number\":\"\"");
    }

    [GeneratedRegex("\"number\":\"[0-9A-F]+\"")]
    private static partial Regex RequestNumber();

    [GeneratedRegex("\"(id|person|number)\":\"?[0-9a-f]{32}\"?")]
    private static partial Regex PersonId();
}
