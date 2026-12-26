using System.Net;
using System.Text;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.FilesCalls;

internal static class WebCallTests
{
    private const string Key = "secret-key-7Qx";

    private const string Refused = "stopped: Agni stopped the program: ";

    private static readonly string s_long = new('a', 2100);

    [Test]
    private static async Task Addresses_are_built_alike_in_compiled_code_and_the_interpreter(CancellationToken cancellationToken)
    {
        using WebCallKit kit = await WebCallKit.CompileAsync("calls", WebCallKit.Sample("calls"), cancellationToken).ConfigureAwait(false);
        foreach ((string name, string expected) in new (string, string)[]
        {
            ("tea", "https://rates.example.com/people/tea/x?q=tea&n=1"),
            ("a b/c?d#e%2f@\\f", "https://rates.example.com/people/a%20b%2Fc%3Fd%23e%252f%40%5Cf/x?q=a%20b%2Fc%3Fd%23e%252f%40%5Cf&n=1"),
            ("line\r\nbreak", "https://rates.example.com/people/line%0D%0Abreak/x?q=line%0D%0Abreak&n=1"),
            ("é漢字", "https://rates.example.com/people/%C3%A9%E6%BC%A2%E5%AD%97/x?q=%C3%A9%E6%BC%A2%E5%AD%97&n=1"),
            ("&n=2", "https://rates.example.com/people/%26n%3D2/x?q=%26n%3D2&n=1"),
            ("..", Refused + "the web address cannot be made: an inserted value made a piece of the path '.' or '..'"),
            (".", Refused + "the web address cannot be made: an inserted value made a piece of the path '.' or '..'"),
            ("", Refused + "the web address cannot be made: an inserted value left a piece of the path empty"),
            (s_long, Refused + "the web address cannot be made: the address with its inserted values is longer than 2048 characters"),
        })
        {
            string compiled = await kit.CallAsync("address", name).ConfigureAwait(false);
            string interpreted = await kit.InterpretAsync("address", [name], cancellationToken).ConfigureAwait(false);
            Check.True(compiled.StartsWith(expected, StringComparison.Ordinal), name + ": " + compiled);
            Check.Equal(compiled, interpreted, name + ": the interpreter agrees");
        }

        Agni.Core.FunctionReach reach = Agni.Core.FunctionReach.Of(kit.Program);
        foreach ((string function, string labels) in new[] { ("address", ""), ("shown", ""), ("rate", "network"), ("order", "network"), ("main", "") })
        {
            Agni.Semantics.FunctionLabels found = reach.LabelsOf(function);
            Check.Equal(labels, string.Join(", ", Agni.Semantics.FunctionLabelNames.Names(found)), function + ": labels");
            if (labels.Length > 0)
            {
                Check.Equal(function + " uses the network: it calls another site", reach.PathTo(function, Agni.Semantics.FunctionLabels.Network)?.Reading, function + ": reading");
            }
        }
    }

    [Test]
    private static async Task Calls_go_through_the_library_and_answers_become_results(CancellationToken cancellationToken)
    {
        using WebCallKit kit = await WebCallKit.CompileAsync("calls", WebCallKit.Sample("calls"), cancellationToken).ConfigureAwait(false);
        foreach ((string name, string function, object[] arguments, HttpStatusCode status, string reply, string expected, int calls, string seen) in new (string, string, object[], HttpStatusCode, string, string, int, string)[]
        {
            ("answer", "rate", ["usd", Key], HttpStatusCode.OK, "{\"rate\":2.5,\"unknown\":[1]}", "ok 2.5", 1, "GET https://rates.example.com/latest/usd?to=usd Bearer " + Key + " "),
            ("encoded", "rate", ["a/b?c", Key], HttpStatusCode.OK, "{\"rate\":1.0}", "ok 1.0", 1, "GET https://rates.example.com/latest/a%2Fb%3Fc?to=a%2Fb%3Fc Bearer " + Key + " "),
            ("missing", "rate", ["usd", Key], HttpStatusCode.NotFound, "{}", "Status(code: 404)", 1, ""),
            ("moved", "rate", ["usd", Key], HttpStatusCode.Redirect, "{}", "Status(code: 302)", 1, ""),
            ("reading retried", "rate", ["usd", Key], HttpStatusCode.ServiceUnavailable, "{}", "Status(code: 503)", 2, ""),
            ("not json", "rate", ["usd", Key], HttpStatusCode.OK, "<html>" + Key, "BadAnswer", 1, ""),
            ("wrong shape", "rate", ["usd", Key], HttpStatusCode.OK, "{\"rate\":\"" + Key + "\"}", "BadAnswer", 1, ""),
            ("too large", "rate", ["usd", Key], HttpStatusCode.OK, "{\"rate\":1.0,\"pad\":\"" + new string('x', 5000) + "\"}", "BadAnswer", 1, ""),
            ("broken letters", "rate", ["usd", Key], HttpStatusCode.OK, "{\"rate\":1.0,\"pad\":\"\u00c3(\"}", "BadAnswer", 1, ""),
            ("broken letters, nothing kept", "remove", ["tea"], HttpStatusCode.OK, "\"\u00ff\"", "BadAnswer", 1, ""),
            ("bad value", "rate", ["..", Key], HttpStatusCode.OK, "{}", "NotSent", 0, ""),
            ("bad key", "rate", ["usd", "two\nlines"], HttpStatusCode.OK, "{}", "NotSent", 0, ""),
            ("body with key", "order", ["tea", Key], HttpStatusCode.OK, "", "ok", 1, "POST https://rates.example.com/orders Bearer " + Key + " {\"item\":\"tea\",\"key\":\"" + Key + "\"}"),
            ("changing not retried", "order", ["tea", Key], HttpStatusCode.ServiceUnavailable, "", "Status(code: 503)", 1, ""),
            ("put", "change", ["tea"], HttpStatusCode.OK, "{\"ignored\":true}", "ok", 1, "PUT https://rates.example.com/orders/tea  \"tea\""),
            ("from CallError", "wrapped", ["usd"], HttpStatusCode.NotFound, "{}", "status 404", 1, "GET https://rates.example.com/latest/usd  "),
            ("from CallError, other case", "wrapped", ["usd"], HttpStatusCode.OK, "[]", "Rates(problem: BadAnswer)", 1, ""),
            ("delete", "remove", ["a b"], HttpStatusCode.NoContent, "", "ok", 1, "DELETE https://rates.example.com/orders/a%20b  "),
        })
        {
            int count = 0;
            string request = string.Empty;
            WebCalls.Forget();
            WebCalls.MakeForTests = site => WebCallKit.Library(site, TimeSpan.FromSeconds(10), async (asked, stop) =>
            {
                count++;
                string body = asked.Content is null ? string.Empty : await asked.Content.ReadAsStringAsync(stop).ConfigureAwait(false);
                request = asked.Method + " " + asked.RequestUri!.AbsoluteUri + " " + asked.Headers.Authorization + " " + body;
                return new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.Latin1.GetBytes(reply)) };
            });
            string answer = await kit.CallAsync(function, arguments).ConfigureAwait(false);
            Check.Equal(expected, answer, name);
            Check.Equal(calls, count, name + ": calls that reached the other site");
            Check.True(seen.Length == 0 || request == seen, name + ": the other site saw " + request);
        }
    }

    [Test]
    private static async Task Calls_end_with_their_request_and_never_show_the_key(CancellationToken cancellationToken)
    {
        using WebCallKit kit = await WebCallKit.CompileAsync("calls", WebCallKit.Sample("calls"), cancellationToken).ConfigureAwait(false);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync().ConfigureAwait(false);
        bool open = true;
        TimeSpan minute = TimeSpan.FromMinutes(1);
        TimeSpan moment = TimeSpan.FromMilliseconds(200);
        foreach ((string name, TimeSpan request, TimeSpan library, bool left, string how, string function, Action? first, string expected, ContainedEnding ending, bool cut, int calls) in new (string, TimeSpan, TimeSpan, bool, string, string, Action?, string, ContainedEnding, bool, int)[]
        {
            ("request time up", moment, minute, false, "silent", "rate", null, string.Empty, ContainedEnding.TimeUp, true, 1),
            ("visitor left", minute, minute, true, "silent", "rate", null, string.Empty, ContainedEnding.VisitorLeft, false, 0),
            ("library time up", minute, moment, false, "silent", "rate", null, "TimedOut", ContainedEnding.Finished, true, 1),
            ("unreachable", minute, minute, false, "throws", "rate", null, "Unreachable", ContainedEnding.Finished, false, 1),
            ("transaction open", minute, minute, false, "answers", "rate", () => OpenTransactions.Add(() => open), Refused + "a call to another site was made while a database transaction is open", ContainedEnding.CheckFailed, false, 0),
            ("transaction open around parallel calls", minute, minute, false, "answers", "both", () => OpenTransactions.Add(() => open), Refused + "a call to another site was made while a database transaction is open", ContainedEnding.CheckFailed, false, 0),
            ("transaction open in a parallel item", minute, minute, false, "answers", "rate", () => InParallelItem(() => OpenTransactions.Add(() => open)), "ok 1.0", ContainedEnding.Finished, false, 1),
            ("get route that reads", minute, minute, false, "answers", "rate", () => CurrentAsker.Enter(new RouteCall([]), "GET /orders"), "ok 1.0", ContainedEnding.Finished, false, 1),
            ("get route that changes", minute, minute, false, "answers", "order", () => CurrentAsker.Enter(new RouteCall([]), "GET /orders"), Refused + "the get route GET /orders called another site with web_post", ContainedEnding.CheckFailed, false, 0),
            ("post route that changes", minute, minute, false, "answers", "order", () => CurrentAsker.Enter(new RouteCall([]), "POST /orders"), "ok", ContainedEnding.Finished, false, 1),
        })
        {
            int count = 0;
            bool stopped = false;
            WebCalls.Forget();
            WebCalls.MakeForTests = site => WebCallKit.Library(site, library, async (asked, stop) =>
            {
                count++;
                if (how == "throws")
                {
                    throw new HttpRequestException("no route to " + Key);
                }

                if (how == "silent")
                {
                    try
                    {
                        await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        stopped = true;
                        throw;
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"rate\":1.0}") };
            });
            (string answer, ContainedEnding ended) = await kit.CallAsync(function, ["usd", Key], request, left ? gone.Token : CancellationToken.None, first).ConfigureAwait(false);
            Check.Equal(ending, ended, name);
            Check.True(answer.StartsWith(expected, StringComparison.Ordinal), name + ": " + answer);
            Check.DoesNotContain(Key, answer);
            Check.Equal(cut, stopped, name + ": the call to the other site was cut off");
            Check.Equal(calls, count, name + ": calls that reached the other site");
        }

        open = false;
        string inTest = await DatabaseTests.InTestAsync(() => kit.CallAsync("rate", "usd", Key), cancellationToken).ConfigureAwait(false);
        Check.True(inTest.StartsWith(Refused + "a test called another site; a test never uses the network.", StringComparison.Ordinal), inTest);
        Check.DoesNotContain(Key, inTest);
        Agni.Core.CoreRunResult interpreted = await Agni.Core.CoreInterpreter.RunTestAsync(kit.Program, "a test never calls another site", TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.True(interpreted.StopMessage?.Contains("a test never uses the network", StringComparison.Ordinal) == true, interpreted.StopMessage ?? "no stop");
        Check.Equal("NotSent", await kit.InterpretAsync("rate", ["..", Key], cancellationToken).ConfigureAwait(false), "the interpreter refuses as compiled code does");
        string limited = await kit.InterpretAsync("rate", ["usd", Key], cancellationToken).ConfigureAwait(false);
        Check.True(limited.StartsWith("WebCall: ", StringComparison.Ordinal), limited);
    }

    [Test]
    private static async Task Written_addresses_compile_only_when_safe(CancellationToken cancellationToken)
    {
        const string Head = "record Rate {\n    rate: Float\n}\n\nchoice Size {\n    Small\n    Large\n}\n\nasync fn main() {\n}\n\n";
        foreach ((string address, string code, string said) in new (string, string, string)[]
        {
            ("web\"https://rates.example.com/a/{name}/{n}/{size}?q={name}&f={ratio}&b={yes}\"", "", ""),
            ("web\"https://rates.example.com\"", "", ""),
            ("web\"https://rates.example.com:443/a\"", "", ""),
            ("web\"https://mail.example.com:8443/a\"", "", ""),
            ("web\"http://rates.example.com/a\"", "AGNI3960", "always uses https://"),
            ("web\"HTTPS://rates.example.com/a\"", "AGNI3960", "https://"),
            ("web\"https://user@rates.example.com/a\"", "AGNI3960", "user name"),
            ("web\"https://10.0.0.1/a\"", "AGNI3960", "number address"),
            ("web\"https://[::1]/a\"", "AGNI3960", "number address"),
            ("web\"https://rates.example.com/a/../b\"", "AGNI3960", "'.' or '..'"),
            ("web\"https://rates.example.com/a#top\"", "AGNI3960", "fragment"),
            ("web\"https://rates.example.com/a%2fb\"", "AGNI3960", "'%'"),
            ("web\"https://rates.example.com/a\\\\b\"", "AGNI3960", "some programs read as '/'"),
            ("web\"https://rates.example.com/a b\"", "AGNI3960", "space or control character"),
            ("web\"https://rates.example.com/a\\nb\"", "AGNI3960", "space or control character"),
            ("web\"https://rates.example.com/ü\"", "AGNI3960", "letters, digits"),
            ("web\"https://rates.example.com/a/\"", "AGNI3960", "empty"),
            ("web\"https://rates.example.com/a?x\"", "AGNI3960", "has no '='"),
            ("web\"https://rates.example.com/" + s_long + "\"", "AGNI3960", "2048"),
            ("web\"https://Rates.example.com/a\"", "AGNI3960", "small letters"),
            ("web\"https://rates.example.com./a\"", "AGNI3960", "ends with a dot"),
            ("web\"https://rates.example.com:0443/a\"", "AGNI3960", "port"),
            ("web\"https://rätes.example.com/a\"", "AGNI3960", ""),
            ("web\"https://rates.example.com:8443/a\"", "AGNI3963", "calls = \"https://rates.example.com, HTTPS://Mail.Example.com:8443, https://rates.example.com:8443\""),
            ("web\"https://mail.example.com/a\"", "AGNI3963", "https://mail.example.com,"),
            ("web\"https://rates.example.com.evil.example/a\"", "AGNI3963", "https://rates.example.com.evil.example"),
            ("web\"https://{name}.example.com/a\"", "AGNI3961", "site is written out"),
            ("web\"https://rates.example.com/a?{name}=1\"", "AGNI3961", "query name"),
            ("web\"https://rates.example.com/a?k={key}\"", "AGNI3962", "bearer: key"),
            ("web\"https://rates.example.com/a/{rate}\"", "AGNI3962", "cannot be inserted"),
            ("web\"https://rates.example.com/a/{[1, 2]}\"", "AGNI3962", "cannot be inserted"),
        })
        {
            string source = Head + "fn made(name: Text, n: Int, size: Size, ratio: Float, yes: Bool, key: Secret, rate: Rate) -> Text {\n    let at = " + address + "\n    return \"{at}\"\n}\n";
            string[] errors = await WebCallKit.ErrorsAsync(source, WebCallKit.Calls, web: true, cancellationToken).ConfigureAwait(false);
            Expect(address, code, said, errors);
        }

        string skill = Path.Combine(FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!, "skills", "agni");
        string guide = (await File.ReadAllTextAsync(Path.Combine(skill, "WEB.md"), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        int section = guide.IndexOf("\n## Call another site\n", StringComparison.Ordinal);
        Check.True(section > 0, "WEB.md explains calls to other sites");
        int start = guide.IndexOf("```agni\n", section, StringComparison.Ordinal) + "```agni\n".Length;
        string example = guide[start..guide.IndexOf("```\n", start, StringComparison.Ordinal)];
        GrammarReader grammar = new(EbnfGrammar.Parse(await File.ReadAllTextAsync(Path.Combine(skill, "grammar.ebnf"), cancellationToken).ConfigureAwait(false)));
        GrammarVerdict verdict = grammar.Read(example);
        Check.True(verdict.Accepted, verdict.Reason);
        Check.Equal(example, Agni.Syntax.Formatter.FormatText(example).Text, "layout of the example");
        Expect("the guide example", "", "", await WebCallKit.ErrorsAsync(example + "\nasync fn main() {\n}\n", "https://rates.example.com", web: true, cancellationToken).ConfigureAwait(false));

        foreach ((string name, string body, bool web, string code, string said) in new (string, string, bool, string, string)[]
        {
            ("nothing kept", "async fn f() -> Result<Nothing, CallError> {\n    return await web_delete(web\"https://rates.example.com/a\")\n}\n", true, "", ""),
            ("no web part", "async fn f() -> Result<Nothing, CallError> {\n    return await web_delete(web\"https://rates.example.com/a\")\n}\n", false, "AGNI3964", "calls = \"https://rates.example.com\""),
            ("own function names", "fn web_get(n: Int) -> Int {\n    return n\n}\n\nfn f() -> Int {\n    return web_get(1)\n}\n", false, "", ""),
            ("kept address", "async fn f() -> Result<Rate, CallError> {\n    let at = web\"https://rates.example.com/a\"\n    return await web_get(at)\n}\n", true, "AGNI3965", "visitor can never choose"),
            ("checked address", "async fn f(at: WebAddress) -> Result<Rate, CallError> {\n    return await web_get(at)\n}\n", true, "AGNI3965", "even a checked WebAddress"),
            ("text key", "async fn f(key: Text) -> Result<Rate, CallError> {\n    return await web_get(web\"https://rates.example.com/a\", bearer: key)\n}\n", true, "AGNI3966", "takes a Secret"),
            ("body on get", "async fn f() -> Result<Rate, CallError> {\n    return await web_get(web\"https://rates.example.com/a\", 1)\n}\n", true, "AGNI3966", "sends no body"),
            ("no body on post", "async fn f() -> Result<Nothing, CallError> {\n    return await web_post(web\"https://rates.example.com/a\")\n}\n", true, "AGNI3966", "the address and the body"),
            ("other label", "async fn f() -> Result<Nothing, CallError> {\n    return await web_delete(web\"https://rates.example.com/a\", token: 1)\n}\n", true, "AGNI3966", "has no 'token:'"),
            ("answer not json", "async fn f() -> Result<fn(Int) -> Int, CallError> {\n    return await web_get(web\"https://rates.example.com/a\")\n}\n", true, "AGNI3967", "read as JSON"),
            ("get route changes", "async fn tell() -> Result<Nothing, CallError> {\n    return await web_post(web\"https://rates.example.com/a\", 1)\n}\n\nasync fn middle() -> Int {\n    let told = await tell()\n    return 1\n}\n\n" + Intent + "get \"/hello\" access public\npub async fn hello() -> Text {\n    let n = await middle()\n    return \"hi\"\n}\n", true, "AGNI3969", "'hello' calls 'middle', which calls 'tell', which calls another site with 'web_post'"),
            ("get route reads", "async fn look() -> Result<Rate, CallError> {\n    return await web_get(web\"https://rates.example.com/a\")\n}\n\n" + Intent + "get \"/hello\" access public\npub async fn hello() -> Text {\n    let n = await look()\n    return \"hi\"\n}\n", true, "", ""),
            ("in parallel", "async fn f() -> Int {\n    let (a, b) = await parallel { web_get(web\"https://rates.example.com/a\"), web_get(web\"https://rates.example.com/b\") }\n    return 1\n}\n", true, "AGNI3970", "step of its own"),
            ("in a pattern", "fn f(t: Text) -> Int {\n    match t {\n        web\"https://rates.example.com/a\" => return 1\n        _ => return 2\n    }\n}\n", true, "AGNI3971", "is a value"),
            ("not closed", "fn f() -> Text {\n    let at = web\"https://rates.example.com/a\n    return \"x\"\n}\n", true, "AGNI1003", "no closing double quote"),
            ("not closed after a value", "fn f(n: Int) -> Text {\n    let at = web\"https://rates.example.com/{n}/a\n    return \"x\"\n}\n", true, "AGNI1003", "no closing double quote"),
            ("value not closed", "fn f(n: Int) -> Text {\n    let at = web\"https://rates.example.com/{n\n    return \"x\"\n}\n", true, "AGNI1006", "inside a value"),
            ("own CallError", "choice CallError {\n    Mine\n}\n\nasync fn f() -> Int {\n    let r = await web_get(web\"https://rates.example.com/a\")\n    return 1\n}\n", true, "AGNI3972", "Rename your type"),
        })
        {
            string[] errors = await WebCallKit.ErrorsAsync(Head + body, WebCallKit.Calls, web, cancellationToken).ConfigureAwait(false);
            Expect(name, code, said, errors);
            Check.True(errors.Length <= 1 || !name.Contains("closed", StringComparison.Ordinal), name + ": only the real fault\n" + string.Join("\n", errors));
        }

        Agni.Semantics.CheckedFile library = await Agni.Emit.ForeignCheck.CheckAsync(Agni.Syntax.Parser.Parse(new Agni.Diagnostics.SourceFile("lib.agni", Head + "async fn f() -> Result<Nothing, CallError> {\n    return await web_delete(web\"https://rates.example.com/a\")\n}\n")),
            Agni.Cli.ProjectFileReader.Read("agni.toml", "kind = \"library\"").Project!.Target, WebCallKit.Root, cancellationToken).ConfigureAwait(false);
        string advice = library.AllDiagnostics.Single(static d => d.Code == "AGNI3964").Message;
        Check.Contains("A library calls no other site", advice);
        Check.DoesNotContain("[web]\n", advice);
    }

    [Test]
    private static async Task Site_lists_are_read_in_any_spelling_and_every_build_reads_them_again(CancellationToken cancellationToken)
    {
        foreach ((string calls, string site, bool listed) in new (string, string, bool)[]
        {
            ("HTTPS://Rates.Example.COM", "https://rates.example.com", true),
            ("https://rates.example.com:443", "https://rates.example.com", true),
            ("https://rates.example.com", "https://rates.example.com:443", true),
            ("  https://mail.example.com ,https://rates.example.com  ", "https://rates.example.com", true),
            ("https://bücher.example", "https://xn--bcher-kva.example", true),
            ("https://rates.example.com.", "https://rates.example.com", false),
            ("https://rates.example.com:8443", "https://rates.example.com", false),
            ("https://rates.example.com", "https://rates.example.com:8443", false),
            ("https://example.com", "https://rates.example.com", false),
            ("https://rates.example.com.evil.example", "https://rates.example.com", false),
            ("", "https://rates.example.com", false),
        })
        {
            string source = "async fn main() {\n}\n\nasync fn f() -> Result<Nothing, CallError> {\n    return await web_delete(web\"" + site + "/a\")\n}\n";
            string[] errors = await WebCallKit.ErrorsAsync(source, calls, web: true, cancellationToken).ConfigureAwait(false);
            Expect(calls + " / " + site, listed ? "" : "AGNI3963", "not in the calls list", errors);
        }

        string folder = WebCallKit.NewFolder("toml");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), "async fn main() {\n    let sent = await web_delete(web\"https://rates.example.com/a\")\n}\n", cancellationToken).ConfigureAwait(false);
            foreach ((string calls, int exit, string said) in new (string, int, string)[]
            {
                ("https://rates.example.com", 0, ""),
                ("https://mail.example.com", 1, "AGNI3963"),
                ("https://rates.example.com", 0, ""),
            })
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), "name = \"shop\"\nversion = \"0.1.0\"\n\n[web]\ncalls = \"" + calls + "\"\n", cancellationToken).ConfigureAwait(false);
                ProcessResult built = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [typeof(Agni.Cli.ProjectFileReader).Assembly.Location, "build", "main.agni"], folder,
                    new Dictionary<string, string?> { ["TMPDIR"] = folder, ["TEMP"] = folder, ["TMP"] = folder }, cancellationToken).ConfigureAwait(false);
                Check.Equal(exit, built.ExitCode, calls + ": " + built.Output + built.Error);
                Check.True((built.Output + built.Error).Contains(said, StringComparison.Ordinal), calls + ": " + built.Output + built.Error);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Proofs_never_take_two_calls_for_one(CancellationToken cancellationToken)
    {
        string folder = WebCallKit.NewFolder("verify");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "calls.agni"), WebCallKit.Sample("calls"), cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), "name = \"shop\"\nversion = \"0.1.0\"\n\n[web]\ncalls = \"" + WebCallKit.Calls + "\"\n", cancellationToken).ConfigureAwait(false);
            ProcessResult verified = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [typeof(Agni.Cli.ProjectFileReader).Assembly.Location, "verify", "calls.agni"], folder,
                new Dictionary<string, string?> { ["TMPDIR"] = folder, ["TEMP"] = folder, ["TMP"] = folder }, cancellationToken).ConfigureAwait(false);
            string shown = string.Join(' ', (verified.Output + verified.Error).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
            Check.Contains("not sure twice ensures result", shown);
            Check.Contains("because it calls another site", shown);
            Check.Contains("0 of 1 promise proved", shown);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void InParallelItem(Action work) => AgniParallel.StartAsync(() =>
    {
        work();
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    private static readonly string Intent = new string('/', 2) + " Says hello.\n";

    private static void Expect(string name, string code, string said, string[] errors)
    {
        if (code.Length == 0)
        {
            Check.True(errors.Length == 0, name + ": " + string.Join("\n", errors));
            return;
        }

        Check.True(errors.Length > 0 && errors[0].StartsWith(code + " ", StringComparison.Ordinal) && errors[0].Contains(said, StringComparison.Ordinal),
            name + ": expected " + code + " saying " + said + ", but found:\n" + string.Join("\n", errors));
    }
}
