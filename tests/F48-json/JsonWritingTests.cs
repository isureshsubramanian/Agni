using System.Globalization;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Obligations;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;

namespace Agni.Tests.JsonGroup;

internal static class JsonWritingTests
{
    private const string Main = "\nfn main() {\n    print(\"ok\")\n}\n";

    [Test]
    private static async Task Values_are_written_or_refused(CancellationToken cancellationToken)
    {
        (string Label, string Value, string Expected)[] rows =
        [
            ("codes keep a web page safe (E4)", "to_json(\"</script>&'/\\u{E9}\\u{1F600}\")", "\"\\u003C/script\\u003E\\u0026'/\u00E9\U0001F600\""),
            ("quotes and control characters (E4)", "to_json(\"\\\"\\\\\\n\\u{D}\\t\\u{0}\\u{7F}\\u{2028}\")", "\"\\\"\\\\\\n\\r\\t\\u0000\\u007F\\u2028\""),
            ("NaN (E3)", "to_json(Rate(currency: \"E\", rate: 0.0 / 0.0))", "CannotWrite | rate: is not a number JSON can hold"),
            ("infinity (E3)", "to_json([1.0, 1.0 / 0.0])", "CannotWrite | [1]: is not a number JSON can hold"),
            ("a number too large (E3)", "to_json([\"a\": 9007199254740992])", "CannotWrite | [\"a\"]: is too large for a JSON number; mark the field 'as text'"),
            ("a reserved character (F5)", "to_json(\"\\u{FFFE}\")", "CannotWrite | the whole value: holds a reserved character that JSON must not carry"),
            ("31 levels (E5)", "to_json(nested(15))", string.Concat(Enumerable.Repeat("{\"kind\":\"node\",\"items\":[", 15)) + "{\"kind\":\"leaf\",\"n\":1}" + string.Concat(Enumerable.Repeat("]}", 15))),
            ("33 levels (E5)", "to_json(nested(16))", "CannotWrite | " + string.Join('.', Enumerable.Repeat("items[0]", 16)) + ": is nested deeper than 32 levels"),
            ("a value nested very deep stops nothing (E5)", "to_json(nested(20000))", "CannotWrite | " + string.Join('.', Enumerable.Repeat("items[0]", 16)) + ": is nested deeper than 32 levels"),
            ("None and Some", "to_json([Some(1), None])", "[1,null]"),
            ("names again, other cases between them and a longer text", "to_json(mixed(40))", "[" + string.Join(',', Enumerable.Range(0, 40).Select(static i => i % 3 == 0 ? "{\"kind\":\"leaf\",\"n\":" + i + "}" : "{\"kind\":\"node\",\"items\":[{\"kind\":\"leaf\",\"n\":-" + i + "}]}")) + "]"),
            ("a name with codes again", "to_json([Coded(a: \"<\"), Coded(a: \"b\"), Coded(a: \"c\")])", "[{\"x\\u003C\\\"y\":\"\\u003C\"},{\"x\\u003C\\\"y\":\"b\"},{\"x\\u003C\\\"y\":\"c\"}]"),
            ("a set in its own order", "to_json(Set([3, 1, 2]))", "[3,1,2]"),
        ];
        string source = JsonKit.Types
            + "fn nested(levels: Int) -> Tree {\n    var tree = Leaf(n: 1)\n    for _ in 0..levels {\n        tree = Node(items: [tree])\n    }\n    return tree\n}\n\n"
            + "record Coded { a: Text json \"x<\\\"y\" }\n\nfn mixed(count: Int) -> List<Tree> {\n    var trees: List<Tree> = []\n    for i in 0..count {\n        if i % 3 == 0 {\n            mut trees.push(Leaf(n: i))\n        } else {\n            mut trees.push(Node(items: [Leaf(n: 0 - i)]))\n        }\n    }\n    return trees\n}\n\n"
            + "fn told(written: Result<Text, JsonError>) -> Text {\n    match written {\n        Ok(text) => return text\n        Err(error) => return shown(error)\n    }\n}\n\nfn main() {\n"
            + string.Concat(rows.Select(static r => "    print(told(" + r.Value + "))\n")) + "}\n";
        source = source.ReplaceLineEndings("\n");
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: "f48written.agni").ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        string[] lines = interpreted.Output.Split('\n');
        for (int i = 0; i < rows.Length; i++)
        {
            Check.Equal(rows[i].Expected, i < lines.Length ? lines[i] : "(no line)", rows[i].Label);
        }

        await BehaviourKit.SameAsInterpreterAsync("f48written", source, string.Concat(rows.Select(static r => r.Expected + "\n")), 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Json_works_in_every_place_of_a_program(CancellationToken cancellationToken)
    {
        const string Source =
            """
            record P {
                x: Int json "ex"
            }

            fn both(t: Text) -> Result<P, JsonError> {
                let p: P = from_json(t)?
                let q: Result<P, JsonError> = from_json(text: t, most: 5 - p.x)
                return q
            }

            async fn later(t: Text) -> Result<P, JsonError> {
                let p: P = from_json(t)?
                return Ok(p)
            }

            record Own {
                a: Int

                fn to_json(n: Int) -> Text {
                    return "mine {a} {n}"
                }

                fn told() -> Text {
                    return to_json(5)
                }
            }

            fn whole(n: Int) -> Int
                requires to_json(n) != Ok("3")
                ensures result == n
            {
                return n
            }

            async fn main() {
                let json = "json is a free name"
                print("{json} {both("\{\"ex\":1}")} {await later("\{\"ex\":2}")} {whole(4)}")
                print("{both("\{\"ex\":5}")} {Own(a: 1).told()}")
                let written: fn(P) -> Bool = fn(p: P) -> Bool { to_json(p) == Ok("\{\"ex\":1}") }
                print("{written(P(x: 1))} {written(P(x: 2))}")
                let read: Result<List<Int>, JsonError> = from_json("[1,2]")
                match read {
                    Ok(list) => {
                        var mine = list
                        mut mine.push(3)
                        print("{mine} {list}")
                    }
                    Err(e) => print(e.kind)
                }
            }

            """;
        await BehaviourKit.SameAsInterpreterAsync(
            "f48places",
            Source.ReplaceLineEndings("\n"),
            "json is a free name Ok(P(x: 1)) Ok(P(x: 2)) 4\nErr(JsonError(kind: \"TooLarge\", problems: [JsonProblem(place: \"the whole text\", message: \"'most:' must be from 1 to 1000000\")])) mine 1 5\ntrue false\n[1, 2, 3] [1, 2]\n",
            0,
            null,
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task Wrong_uses_do_not_compile(CancellationToken cancellationToken)
    {
        const string Read = "fn read(t: Text) -> Result<";
        const string Body = ", JsonError> {\n    return from_json(t)\n}\n";
        (string Label, string Source, DiagnosticCodeInfo Code, string Marked)[] rows =
        [
            ("no type", "fn f(t: Text) {\n    let a = from_json(t)\n}\n", DiagnosticCodes.JsonTypeUnknown, "from_json"),
            ("a function", "record R { f: fn(Int) -> Int }\n" + Read + "R" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("a keeper", "keeper K {\n    var n: Int\n}\nfn f(k: K) -> Result<Text, JsonError> {\n    return to_json(k)\n}\n", DiagnosticCodes.JsonTypeWrong, "k"),
            ("an interface", "interface S {\n    fn area() -> Int\n}\nfn f(s: S) -> Result<Text, JsonError> {\n    return to_json(s)\n}\n", DiagnosticCodes.JsonTypeWrong, "s"),
            ("a Result inside", "record R { r: List<Result<Int, Text>> }\n" + Read + "R" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("a map with other keys", Read + "Map<Int, Int>" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("a type parameter", "fn read<T>(t: Text) -> Result<List<T>" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("a type parameter no field uses", "record P<T> { n: Int }\nfn f<T>(p: P<T>) -> Result<Text, JsonError> {\n    return to_json(p)\n}\n", DiagnosticCodes.JsonTypeWrong, "p"),
            ("a rule that reads its own type", "type N = Int where fits(value)\nfn fits(n: Int) -> Bool {\n    let r: Result<N, JsonError> = from_json(\"{n}\")\n    return match r {\n        Ok(_) => true\n        Err(_) => false\n    }\n}\n", DiagnosticCodes.RangeRuleCallMayStop, "fits(value)"),
            ("a rule that reads its own type directly", "type N = Int where good(from_json(\"{value}\"))\nfn good(r: Result<N, JsonError>) -> Bool {\n    return match r {\n        Ok(_) => true\n        Err(_) => false\n    }\n}\n", DiagnosticCodes.RangeRuleCallMayStop, "from_json(\"{value}\")"),
            ("200 fields and a kind", "choice C { One(" + string.Join(", ", Enumerable.Range(0, 200).Select(static i => "f" + i + ": Int")) + "), Two }\n" + Read + "C" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("a case field called kind", "choice C { One(kind: Int), Two }\n" + Read + "C" + Body, DiagnosticCodes.JsonTypeWrong, "from_json"),
            ("two fields with one name", "record R { a: Int json \"x\", b: Int json \"x\" }\n", DiagnosticCodes.JsonNameWrong, "\"x\""),
            ("two cases with one name", "choice C { A, B json \"A\" }\n", DiagnosticCodes.JsonNameWrong, "\"A\""),
            ("an empty name", "record R { a: Int json \"\" }\n", DiagnosticCodes.JsonNameWrong, "\"\""),
            ("as text on a text", "record R { a: Text as text }\n", DiagnosticCodes.JsonAsTextWrong, "as"),
            ("most: too large", Read + "Int, JsonError> {\n    return from_json(t, most: 1_000_001)\n}\n", DiagnosticCodes.JsonOptionWrong, "1_000_001"),
            ("a made error", "fn f() -> JsonProblem {\n    return JsonProblem(place: \"\", message: \"\")\n}\n", DiagnosticCodes.JsonErrorMade, "JsonProblem"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic found = CheckerKit.RejectedWith(row.Source + Main, row.Code);
            Check.Equal(row.Marked, CheckerKit.Underlined(found), row.Label);
        }

        CheckerKit.Accepted(CheckerKit.CheckText("choice C { One(which: Int json \"code\"), Two }\n" + Read + "C" + Body + Main));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Proofs_know_the_rules_and_the_limit_and_nothing_else(CancellationToken cancellationToken)
    {
        const string Head = "type Q = Int where value >= 1 and value <= 1000\nrecord Line { q: Q, n: Int }\nrecord Order { lines: List<Line> }\n";
        static string Function(string type, string options, string promise, string value, string otherwise) =>
            Head + "fn f(t: Text) -> Int\n    " + promise + "\n{\n    let r: Result<" + type + ", JsonError> = from_json(t" + options + ")\n    match r {\n        Ok(v) => return " + value + "\n        Err(_) => return " + otherwise + "\n    }\n}\n";
        (string Label, string Source, string Promise, bool Proved)[] rows =
        [
            ("the limit of a list", Function("List<Int>", ", most: 50", "ensures result <= 50", "v.length", "0"), "ensures result <= 50", true),
            ("the limit is included", Function("List<Int>", ", most: 50", "ensures result <= 49", "v.length", "0"), "ensures result <= 49", false),
            ("the usual limit, inside a record", Function("Order", "", "ensures result <= 1000", "v.lines.length", "0"), "ensures result <= 1000", true),
            ("the rule of a field", Function("Line", "", "ensures result >= 1", "v.q", "1"), "ensures result >= 1", true),
            ("a field without a rule", Function("Line", "", "ensures result >= 1", "v.n", "1"), "ensures result >= 1", false),
            ("reading may fail", Function("Int", "", "ensures result != 0", "1", "0"), "ensures result != 0", false),
            ("writing may fail", "fn f(n: Int) -> Bool\n    ensures result\n{\n    return to_json(n) != Err(broken())\n}\n\nfn broken() -> JsonError {\n    let r: Result<Int, JsonError> = from_json(\"\")\n    match r {\n        Ok(_) => return broken()\n        Err(e) => return e\n    }\n}\n", "ensures result", false),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerificationReport report = ProvedKit.Verify(row.Source + Main, cancellationToken);
            Check.Equal(row.Proved, ProvedKit.Promise(report, "f", row.Promise).Proved, row.Label);
            ProvedKit.EveryProofPassesTheKernel(report);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Errors_are_never_made_up_as_inputs(CancellationToken cancellationToken)
    {
        const string Types = "record Item { sku: Text }\nrecord One { two: Two }\nrecord Two { three: Three }\nrecord Three { r: Result<Int, JsonError> }\n\n"
            + "fn read(t: Text) -> Result<Item, JsonError> {\n    return from_json(t)\n}\n\nfn failed(r: Result<Int, JsonError>) -> Bool {\n    return match r {\n        Ok(_) => false\n        Err(_) => true\n    }\n}\n\n"
            + "keeper Log {\n    var e: JsonError\n    var n: Int\n\n    invariant n >= 0\n}\n\nfn logged(k: Log) -> Bool\n    ensures result\n{\n    with k {\n        return k.n < 5\n    }\n}\n\n"
            + "fn huge(xs: List<JsonError>) -> Bool\n    requires xs.length >= 500\n    ensures result\n{\n    return xs[400].problems.length > 0\n}\n\n"
            + "fn slow(n: Int) -> Bool {\n    var i = 0\n    while n > 500 and i < 10_000_000 {\n        i += 1\n    }\n    return true\n}\n\n"
            + "choice Answer { Good(n: Int), Bad(e: JsonError, more: List<JsonError>) }\n\nfn medium() -> Bool {\n    var i = 0\n    while i < 60_000 {\n        i += 1\n    }\n    return true\n}\n\n";
        const string Shapes = "interface Shape {\n    fn size() -> Int\n}\n\nrecord Empty: Shape {\n    fn size() -> Int {\n        return 0\n    }\n}\n\nrecord Flag: Shape {\n    on: Bool\n    fn size() -> Int {\n        return if on { 1 } else { 2 }\n    }\n}\n\nfn check(s: Shape) -> Bool\n    ensures result\n{\n    return s.size() <= 2\n}\n" + Main;
        (string Name, string Input, string Rule, string Body, string Tested, string Verified)[] rows =
        [
            ("first", "e: JsonError", "", "e.problems.length <= 3", "BROKEN first ", "Broken first "),
            ("exact", "e: JsonError", "", "e.problems.length != 3", "BROKEN exact ", "Broken exact "),
            ("pair", "xs: List<Result<Int, JsonError>>", "", "xs.length < 2 or not (failed(xs[0]) and failed(xs[1]))", "BROKEN pair ", "Broken pair "),
            ("deep", "x: One", "", "not failed(x.two.three.r)", "BROKEN deep ", "not sure deep "),
            ("own", "e: JsonError", "", "e.problems[0].place != \"sku\"", "BROKEN own ", ""),
            ("long", "e: JsonError", "", "e.problems[0].place.length < 25", "BROKEN long ", "Broken long "),
            ("needed", "e: JsonError", "e.problems.length == 3", "false", "BROKEN needed ", "Broken needed "),
            ("filled", "e: JsonError", "", "e.problems.length >= 1 and e.problems.length <= 20", "TESTED filled (100 inputs, 100 with a JsonError)", "not sure filled "),
            ("alone", "e: JsonError", "", "e.problems.length == 1 or e.problems[1].place != \"the whole text\"", "TESTED alone (100 inputs, 100 with a JsonError)", "not sure alone "),
            ("either", "r: Result<Int, JsonError>", "", "failed(r) or not failed(r)", "TESTED either (200 inputs, ", ""),
            ("plain", "n: Int", "", "n == n", "TESTED plain (100 inputs)", ""),
            ("never", "e: JsonError", "e.problems.length == 0", "false", "NOT TESTED never", ""),
            ("late", "n: Int, r: Result<Int, JsonError>", "", "slow(n) and not failed(r)", "BROKEN late ", ""),
            ("slower", "n: Int, r: Result<Int, JsonError>", "", "slow(n)", "with a JsonError.", ""),
            ("costly", "e: JsonError, n: Int", "slow(n * 0 + 501) and n < n", "true", "NOT TESTED costly: the limit for the work with JsonErrors was reached", ""),
            ("busy", "r: Result<Int, JsonError>", "", "medium()", "TESTED busy (", ""),
            ("picked", "a: Answer, n: Int", "", "medium() and (n < 60 or n > 75)", "BROKEN picked ", ""),
            ("logged_too", "k: Log", "", "true", "TESTED logged_too (", "Broken logged "),
            ("small", "n: Int, r: Result<Int, JsonError>", "", "n < 5", "BROKEN small ", "Broken small "),
        ];
        string source = Types + string.Concat(rows.Select(static row => "fn " + row.Name + "(" + row.Input + ") -> Bool\n"
            + (row.Rule.Length == 0 ? string.Empty : "    requires " + row.Rule + "\n") + "    ensures result\n{\n    return " + row.Body + "\n}\n\n")) + Main;
        using CliKit kit = CliKit.Open("json-inputs");
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", await kit.WriteAsync("shapes.agni", Shapes, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        Check.Contains("(11 more)", string.Join(' ', plain.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        foreach (string[] command in new[] { new[] { "test", "--generated", "--save" }, ["verify", "--save"] })
        {
            string path = await kit.WriteAsync(command[0] + ".agni", source, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, [.. command, path]).ConfigureAwait(false);
            string output = string.Join(' ', (result.Output + result.Error).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            string[] missing = [.. rows.Select(row => command[0] == "verify" ? row.Verified : row.Tested).Where(wanted => !output.Contains(wanted, StringComparison.Ordinal))];
            Check.Equal(string.Empty, string.Join(", ", missing), command[0] + " misses");
            string[] busy = output.Split("TESTED busy (");
            Check.True(busy.Length == 1 || int.Parse(busy[1].Split(' ')[0], CultureInfo.InvariantCulture) >= 100, "busy ran fewer inputs than without errors");
            Check.DoesNotContain("bug in agni", output);
            Check.Contains("is made only by 'from_json' and 'to_json'", output);
            Check.Contains(command[0] == "verify" ? "test \"small " : "test \"small generated failing input\"", await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            Check.Equal(1, result.ExitCode);
        }
    }

    [Test]
    private static async Task Programs_with_json_need_a_safe_dotnet(CancellationToken cancellationToken)
    {
        const string Source = "fn read(t: Text) -> Result<Int, JsonError> {\n    return from_json(t)\n}\n" + Main;
        using CodeGenKit kit = CodeGenKit.Open("json-version");
        foreach ((string name, string source, string version) in new[] { ("with", Source, "11.0.1"), ("without", Main, "11.0.0") })
        {
            _ = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
            string settings = await File.ReadAllTextAsync(Path.Combine(kit.OutputFolder, name + ".runtimeconfig.json"), cancellationToken).ConfigureAwait(false);
            using JsonDocument read = JsonDocument.Parse(settings);
            Check.Equal(version, read.RootElement.GetProperty("runtimeOptions").GetProperty("framework").GetProperty("version").GetString(), name);
        }

        const string Refusal = "JSON needs .NET 11.0.1 or later, and this program is running on .NET 11.0.0, which has known security holes; ";
        var old = new Version(11, 0, 0);
        Check.Equal(Refusal + "install the newest .NET 11 and start the program again; JSON was asked for", JsonVersion.Refusal(old, dynamicCodeSupported: true));
        Check.Equal(Refusal + "build the program again with an up-to-date Agni and .NET; JSON was asked for", JsonVersion.Refusal(old, dynamicCodeSupported: false));
        foreach (var good in new[] { new Version(11, 0, 1), new Version(11, 0, 12), new Version(12, 0, 0) })
        {
            Check.Equal<string?>(null, JsonVersion.Refusal(good), good.ToString());
        }
    }

    [Test]
    private static Task Damaged_texts_are_never_read_more_loosely_than_dotnet_reads_them(CancellationToken cancellationToken)
    {
        const string Start = "{\"id\":7,\"name\":\"a\\u00e9\",\"more\":[1,{\"b\":null}],\"rate\":1.5e3}";
        const string Marks = "{}[]\",:0123456789.eE+-\\u truefalsn'/\u002A\n\u00E9";
        const string Fields = "!id\uFFFF!name\uFFFF?rate";
        var strict = new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 };
        var random = new Random(48);
        int accepted = 0;
        for (int round = 0; round < 40_000; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = Start;
            for (int change = random.Next(1, 4); change > 0; change--)
            {
                int at = random.Next(text.Length);
                string mark = Marks[random.Next(Marks.Length)].ToString();
                text = random.Next(3) switch
                {
                    0 => text.Remove(at, 1),
                    1 => text.Insert(at, mark),
                    _ => text.Remove(at, 1).Insert(at, mark),
                };
            }

            JsonInput input = AgniJson.Open(text, 1000, true);
            if (AgniJson.BeginRecord(input, Fields))
            {
                for (long field = AgniJson.NextField(input); field >= 0; field = AgniJson.NextField(input))
                {
                    _ = field switch
                    {
                        0 => (object)AgniJson.ReadInt(input),
                        1 => AgniJson.ReadText(input),
                        _ => AgniJson.ReadFloat(input),
                    };
                }
            }

            if (!AgniJson.Finish(input))
            {
                Check.True(AgniJson.ErrorCount(input) is >= 1 and <= 20, "a refused text has 1 to 20 problems: " + text);
                continue;
            }

            accepted++;
            try
            {
                using JsonDocument read = JsonDocument.Parse(text, strict);
                Check.Equal(JsonValueKind.Object, read.RootElement.ValueKind, text);
            }
            catch (JsonException looser) when (!looser.Message.Contains("uplicate", StringComparison.Ordinal))
            {
                Check.Fail("Agni read a text that .NET refuses: " + text + " " + looser.Message);
            }
            catch (JsonException)
            {
            }
        }

        Check.True(accepted > 1000, "enough texts stay good: " + accepted);
        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_library_keeps_its_json_names(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("json-library");
        _ = await kit.WriteAsync("agni.toml", "name = \"shop\"\nversion = \"1.0.0\"\ntarget = \"net11.0\"\nkind = \"library\"\nauthors = \"A\"\ndescription = \"B\"\n", cancellationToken).ConfigureAwait(false);
        string path = await kit.WriteAsync("shop.agni", "pub choice Way { Fast json \"fast\", Slow(days: Int json \"inDays\") json \"slow\" }\n\npub record Item {\n    id: Int json \"itemId\" as text\n    way: Way\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", path).ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, built.Output + built.Error);
        ProcessResult contract = await kit.AgniAsync(cancellationToken, "contracts", Path.Combine(kit.Folder, "bin", "shop.dll")).ConfigureAwait(false);
        foreach (string line in new[] { "id: Int json \"itemId\" as text", "Fast json \"fast\"", "Slow(days: Int json \"inDays\") json \"slow\"" })
        {
            Check.Contains(line, contract.Output);
        }

        string messy = await kit.WriteAsync("messy.agni", "record  Item {\n  id :Int   json  \"itemId\"   as   text\n}\n" + Main, cancellationToken).ConfigureAwait(false);
        _ = await kit.AgniAsync(cancellationToken, "fmt", messy).ConfigureAwait(false);
        Check.Contains("    id: Int json \"itemId\" as text\n", await File.ReadAllTextAsync(messy, cancellationToken).ConfigureAwait(false));
    }
}
