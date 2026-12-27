using System.Text.Json;
using Agni.Tests.InLanguageTests;
using Agni.TestRunner;

namespace Agni.Tests.Tested;

internal static class GeneratedCommandTests
{
    private static async Task<string> CopyAsync(TestKit kit, string name, CancellationToken cancellationToken)
    {
        string target = Path.Combine(kit.Folder, name);
        await File.WriteAllBytesAsync(target, await File.ReadAllBytesAsync(GeneratedKit.SamplePath(name), cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);
        return target;
    }

    [Test(Smoke = true)]
    private static async Task The_generated_command_saves_a_reproducible_failure_once(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("saved failure reproduces", A_broken_function_is_caught_shown_and_saved_as_a_test_that_agni_test_repeats),
            ("duplicate lookups distinguish twins", async token =>
            {
                using TestKit kit = TestKit.Open("generated-lookup-twins");
                string intent = new string('/', 2) + " Finds the first occurrence of the requested item.\n";
                const string simple = """
                    pub fn find(items: List<Text>, wanted: Text) -> Int
                        requires items.length == 5
                    {
                        var i = 0
                        for item in items {
                            if item == wanted { return i }
                            i += 1
                        }
                        return -1
                    }
                    """;
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "simple.agni"), intent + simple, token).ConfigureAwait(false);
                string path = Path.Combine(kit.Folder, "fast.agni");
                string correct = "refines simple\n\n" + intent + simple.Replace("    requires items.length == 5\n", string.Empty, StringComparison.Ordinal);
                await File.WriteAllTextAsync(path, correct, token).ConfigureAwait(false);
                ProcessResult matching = await kit.AgniAsync(token, "test", "fast.agni", "--generated").ConfigureAwait(false);
                Check.Equal(0, matching.ExitCode, matching.Output + matching.Error);
                Check.Contains("TESTED", matching.Output);

                await File.WriteAllTextAsync(path, "refines simple\n\n" + intent + """
                    pub fn find(items: List<Text>, wanted: Text) -> Int {
                        var i = 0
                        var found = -1
                        for item in items {
                            if item == wanted { found = i }
                            i += 1
                        }
                        return found
                    }
                    """, token).ConfigureAwait(false);
                ProcessResult different = await kit.AgniAsync(token, "test", "fast.agni", "--generated").ConfigureAwait(false);
                Check.Equal(1, different.ExitCode, different.Output + different.Error);
                Check.Contains("give different answers", different.Output);
            }),
            ("transitive input names the missing use", Missing_input_use_is_reported),
            ("saved imported range", A_saved_set_with_an_imported_range_repeats),
            ("saved empty set", async token =>
            {
                using TestKit kit = TestKit.Open("generated-empty-set");
                string path = Path.Combine(kit.Folder, "empty.agni");
                await File.WriteAllTextAsync(path, """
                    fn count(mut items: Set<Byte>) -> Int
                        ensures result == items.length + 1
                    {
                        return items.length
                    }
                    """, token).ConfigureAwait(false);
                ProcessResult generated = await kit.AgniAsync(token, "test", "empty.agni", "--generated").ConfigureAwait(false);
                Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
                Check.Contains("input: items = Set([])", generated.Output);
                string saved = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                Check.Contains("test \"count generated failing input\" {\n    var items: Set<Byte> = Set([])\n    let _ = count(mut items)\n}", saved);

                ProcessResult again = await kit.AgniAsync(token, "test", "empty.agni").ConfigureAwait(false);
                Check.Equal(1, again.ExitCode, again.Output + again.Error);
                Check.Contains("FAIL  count generated failing input", again.Output);
                Check.Contains("count broke its promise ensures result == items.length + 1", again.Output);
            }),
            ("changed values keep their written types", async token =>
            {
                using TestKit kit = TestKit.Open("generated-typed-vars");
                string path = Path.Combine(kit.Folder, "typed.agni");
                await File.WriteAllTextAsync(path, """
                    type Qty = Int where value >= 1 and value <= 10

                    fn low(mut q: Qty) {
                        q = 1
                    }

                    fn count(mut items: List<Int>, owned note: Text?, mut q: Qty) -> Int
                        ensures result > 50
                    {
                        low(mut q)
                        return items.length
                    }
                    """, token).ConfigureAwait(false);
                ProcessResult verified = await kit.AgniAsync(token, "verify", "typed.agni", "--compiled", "--save").ConfigureAwait(false);
                Check.Equal(1, verified.ExitCode, verified.Output + verified.Error);
                string saved = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                Check.Contains("    var items: List<Int> = ", saved);
                Check.Contains("    var note: Text? = ", saved);
                Check.Contains("    var q: Qty = ", saved);
            }),
            ("a keeper inside a record is made whole and keeps its range rules", async token =>
            {
                using TestKit kit = TestKit.Open("generated-keeper-range");
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "tank.agni"), """
                    type Pct = Int where value >= 0 and value <= 100

                    keeper Tank {
                        var levels: List<Pct>
                    }

                    record Meter {
                        tank: Tank
                    }

                    fn room(m: Meter) -> Int
                        ensures result <= 100
                    {
                        let t = m.tank
                        with t {
                            var left = 0
                            for x in t.levels {
                                left = 100 / (101 - x)
                            }
                            return left
                        }
                    }
                    """, token).ConfigureAwait(false);
                foreach (string[] words in (string[][])[["verify", "tank.agni"], ["test", "tank.agni", "--generated"]])
                {
                    ProcessResult result = await kit.AgniAsync(token, words).ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, result.Output + result.Error);
                    Check.DoesNotContain("broken    ", result.Output.ToLowerInvariant());
                }
            }),
            ("empty lists keep the types of generic records and interfaces", async token =>
            {
                using TestKit kit = TestKit.Open("generated-typed-empty");
                string path = Path.Combine(kit.Folder, "typed.agni");
                await File.WriteAllTextAsync(path, """
                    interface Shape {
                        fn area() -> Int
                    }

                    record Tile: Shape {
                        fn area() -> Int {
                            return 1
                        }
                    }

                    record Box<T> {
                        items: List<T>
                    }

                    type Qty = Int where value >= 1 and value <= 10

                    record Held<T> {
                        v: T
                    }

                    fn hold(mut h: Held<Qty>)
                        ensures h.v > 10
                    {
                        h.v = 1
                    }

                    fn fill(mut b: Box<Int>)
                        ensures b.items.length > 5
                    {
                        mut b.items.push(1)
                    }

                    fn collect<T: Shape>(mut xs: List<T>, x: T)
                        ensures xs.length > 5
                    {
                        mut xs.push(x)
                    }
                    """, token).ConfigureAwait(false);
                ProcessResult verified = await kit.AgniAsync(token, "verify", "typed.agni", "--compiled", "--save").ConfigureAwait(false);
                Check.Equal(1, verified.ExitCode, verified.Output + verified.Error);
                Check.Contains("3 broken", verified.Output);
                string saved = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                Check.Contains("    var h: Held<Qty> = Held<Qty>(v: ", saved);
                Check.Contains("    var b: Box<Int> = Box<Int>(items: [])", saved);
                Check.Contains("    var xs: List<Tile> = []", saved);
            }),
            ("no duplicate on rerun", A_second_run_does_not_save_the_same_test_twice),
            ("no ensures lines", A_file_without_ensures_lines_has_no_generated_tests),
            ("eligible main was called", static async token =>
            {
                using TestKit kit = TestKit.Open("generated-main");
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "main.agni"),
                    "fn main() -> Int\n    ensures result == 0\n{\n    return 0\n}\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "test", "main.agni", "--generated").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Error);
                Check.Contains("main was called.\n", result.Output.ReplaceLineEndings("\n"));
            }),
            ("large text requirements", static async token =>
            {
                using TestKit kit = TestKit.Open("generated-large-text");
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "long.agni"), """
                    fn minimum(s: Text) -> Int
                        requires s.length >= 100000
                        ensures result >= 100000
                    { return s.length }

                    fn exact(s: Text) -> Int
                        requires s.length == 100001
                        ensures result == 100001
                    { return s.length }
                    """, token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "test", "long.agni", "--generated").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Output + result.Error);
                Check.Contains("TESTED      minimum  (100 inputs;", result.Output);
                Check.Contains("TESTED      exact  (100 inputs;", result.Output);
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "longfail.agni"), """
                    fn long_fail(s: Text) -> Int
                        requires s.length >= 100000
                        ensures result == 0
                    { return s.length }
                    """, token).ConfigureAwait(false);
                ProcessResult failing = await kit.AgniAsync(token, "test", "longfail.agni", "--generated").ConfigureAwait(false);
                Check.Equal(1, failing.ExitCode, failing.Output + failing.Error);
                Check.Contains("BROKEN      long_fail", failing.Output);
                Check.Contains("... (cut short)", failing.Output);
                Check.Contains("not saved: the failing input is too long to save as a test", failing.Output);

                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "rare.agni"), """
                    fn rare(s: Text) -> Bool
                        requires s.length == 10 and s == "x"
                        ensures result
                    { return true }

                    fn later() -> Bool
                        ensures result
                    { return true }
                    """, token).ConfigureAwait(false);
                ProcessResult retry = await kit.AgniAsync(token, "test", "rare.agni", "--generated", "--time-limit", "10s").ConfigureAwait(false);
                Check.Equal(0, retry.ExitCode, retry.Output + retry.Error);
                Check.Contains("NOT TESTED  rare: none of the 2001 generated inputs met its requires lines or type rules", retry.Output);
                Check.Contains("TESTED      later  (1 input)", retry.Output);
            }),
            ("large list requirements", static async token =>
            {
                using TestKit kit = TestKit.Open("generated-large-list");
                string path = Path.Combine(kit.Folder, "long.agni");
                await File.WriteAllTextAsync(path, """
                    fn count(xs: List<Int>) -> Int
                        requires xs.length <= 100000
                        ensures result <= 100000
                    { return xs.length }

                    fn too_short(xs: List<Int>) -> Int
                        requires xs.length <= 100000
                        ensures result < 100000
                    { return xs.length }
                    """, token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "test", "long.agni", "--generated").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("TESTED      count  (100 inputs)", result.Output);
                Check.Contains("BROKEN      too_short  (failed on input 1)", result.Output);
                Check.Contains("input: xs = [", result.Output);
                Check.Contains("... (cut short)", result.Output);
                Check.Contains("not saved: the failing input is too long to save as a test", result.Output);
            }),
            ("text generation cap", static async token =>
            {
                using TestKit kit = TestKit.Open("generated-text-cap");
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "cap.agni"), """
                    fn too_long(s: Text) -> Int
                        requires s.length >= 200_000_000
                        ensures result >= 200_000_000
                    { return s.length }

                    fn loose_upper(s: Text) -> Int
                        requires s.length <= 1_000_000_000
                        ensures result <= 1_000_000_000
                    { return s.length }
                    """, token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "test", "cap.agni", "--generated").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Output + result.Error);
                Check.Contains("NOT TESTED  too_long: a requires length exceeds the generation limit of 1000000", result.Output);
                Check.Contains("TESTED      loose_upper  (100 inputs)", result.Output);
            }),
            ("large upper bound still tests empty text", static async token =>
            {
                using TestKit kit = TestKit.Open("generated-upper-text");
                await File.WriteAllTextAsync(Path.Combine(kit.Folder, "upper.agni"), """
                    fn first(s: Text) -> Text
                        requires s.length <= 100_000
                        ensures result.length == 1
                    { return s[0] }
                    """, token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "test", "upper.agni", "--generated").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("BROKEN      first", result.Output);
                Check.Contains("input: s = \"\"", result.Output);
            }),
            ("async fn saved and repeated", A_broken_async_fn_is_saved_with_await_and_an_async_fn_that_calls_dotnet_is_refused),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_broken_function_is_caught_shown_and_saved_as_a_test_that_agni_test_repeats(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-broken");
        string path = await CopyAsync(kit, "tested-broken.agni", cancellationToken).ConfigureAwait(false);
        string before = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "tested-broken.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Error);
        Check.Equal(
            "BROKEN      withdraw  (failed on input 1)\n"
            + "      input: balance = 1, amount = 1\n"
            + "      Agni stopped the program: withdraw broke its promise ensures result == balance - amount at tested-broken.agni:8:5\n"
            + "      saved as the test \"withdraw generated failing input\" at the end of tested-broken.agni; 'agni test' repeats it\n"
            + "TESTED      deposit  (100 inputs; 504 more did not meet its requires lines or type rules)\n"
            + "main was not called.\n"
            + "Result: 1 tested, 1 broken, 0 not tested, 2 total in # s (seed 1, up to 100 inputs per function)\n",
            TestKit.WithoutTimes(result.Output),
            "report");
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(after.StartsWith(before.TrimEnd('\n'), StringComparison.Ordinal), "the file is only added to");
        Check.Contains("\n\ntest \"withdraw generated failing input\" {\n    let _ = withdraw(", after);

        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "tested-broken.agni").ConfigureAwait(false);
        Check.Equal(1, again.ExitCode, "the saved test fails in the compiled program");
        Check.Contains("FAIL  withdraw generated failing input  (# ms)\n      Agni stopped the program: withdraw broke its promise ensures result == balance - amount at tested-broken.agni:8:5\n", TestKit.WithoutTimes(again.Output));
        Check.Contains("PASS  withdraws a little", again.Output);

        ProcessResult format = await kit.AgniAsync(cancellationToken, "fmt", "--check", "tested-broken.agni").ConfigureAwait(false);
        Check.Equal(0, format.ExitCode, "the saved test is in the standard layout: " + format.Output + format.Error);
    }

    private static async Task A_broken_async_fn_is_saved_with_await_and_an_async_fn_that_calls_dotnet_is_refused(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-async");
        string path = Path.Combine(kit.Folder, "both.agni");
        await File.WriteAllTextAsync(
            path,
            "foreign \"System.IO.File\" {\n    async fn ReadAllTextAsync(path: Text) -> Result<Text, ForeignError>\n}\n\n"
            + "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\n"
            + "async fn both(xs: List<Int>) -> Int\n    ensures result == count(xs) + count(xs) + 1\n{\n    let (a, b) = await parallel { count(xs), count(xs) }\n    return a + b\n}\n\n"
            + "async fn size_of(path: Text) -> Int\n    ensures result >= 0\n{\n    match await ReadAllTextAsync(path) {\n        Ok(text) => return text.length\n        Err(why) => return 0\n    }\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "both.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code: " + result.Output + result.Error);
        Check.Equal(
            "TESTED      count  (100 inputs)\n"
            + "BROKEN      both  (failed on input 1)\n"
            + "      input: xs = []\n"
            + "      Agni stopped the program: both broke its promise ensures result == count(xs) + count(xs) + 1 at both.agni:15:5\n"
            + "      saved as the test \"both generated failing input\" at the end of both.agni; 'agni test' repeats it\n"
            + "NOT TESTED  size_of: it calls .NET, directly or through another function, and such a call may change things outside the program\n"
            + "main was not called.\n"
            + "Result: 1 tested, 1 broken, 1 not tested, 3 total in # s (seed 1, up to 100 inputs per function)\n",
            TestKit.WithoutTimes(result.Output),
            "report");
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Contains("\n\ntest \"both generated failing input\" {\n    let _ = await both([])\n}\n", after);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "both.agni").ConfigureAwait(false);
        Check.Equal(1, again.ExitCode, "the saved test fails in the compiled program");
        Check.Contains("FAIL  both generated failing input  (# ms)\n      Agni stopped the program: both broke its promise ensures result == count(xs) + count(xs) + 1 at both.agni:15:5\n", TestKit.WithoutTimes(again.Output));
    }

    private static async Task A_saved_set_with_an_imported_range_repeats(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-imported-range");
        string path = Path.Combine(kit.Folder, "app.agni");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "keys.agni"),
            "pub type Key = Int where value >= 1 and value <= 9\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path,
            "use keys\n\ntype Local = Int where value >= 1 and value <= 9\n\nfn count(mut s: Set<keys.Key>, mut m: Map<Local, Int>) -> Int\n    requires s.length > 0 and m.length > 0\n    ensures result == 0\n{\n    return s.length + m.length\n}\n",
            cancellationToken).ConfigureAwait(false);

        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
        Check.Contains("saved as the test", generated.Output);
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Contains("var s: Set<keys.Key> = Set([", saved);
        Check.Contains("var m: Map<Local, Int> = [", saved);
        Check.Contains("let _ = count(mut s, mut m)", saved);

        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "app.agni").ConfigureAwait(false);
        Check.Equal(1, again.ExitCode, again.Output + again.Error);
        Check.Contains("FAIL  count generated failing input", again.Output);
        Check.Contains("count broke its promise ensures result == 0", again.Output);
    }

    private static async Task Missing_input_use_is_reported(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-missing-use");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "data.agni"),
            "pub record Inner { n: Int }\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "lib.agni"),
            "use data\npub record Box { inner: data.Inner }\n", cancellationToken).ConfigureAwait(false);
        const string source = "use lib\nfn f(b: lib.Box) -> Int\n    ensures result > 0\n{ return 0 }\n";
        string path = Path.Combine(kit.Folder, "app.agni");
        await File.WriteAllTextAsync(path, source, cancellationToken).ConfigureAwait(false);
        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
        Check.Contains("the test cannot be saved because the file needs 'use data'", generated.Output);
        Check.Equal(source, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "file unchanged");
        ProcessResult verified = await kit.AgniAsync(cancellationToken, "verify", "app.agni", "--compiled").ConfigureAwait(false);
        Check.Equal(1, verified.ExitCode, verified.Output + verified.Error);
        Check.Contains("Broken", verified.Output);
    }

    private static async Task A_saved_input_names_the_file_of_its_types(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-imported-types");
        string path = Path.Combine(kit.Folder, "app.agni");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "goods.agni"),
            "pub record Box {\n    n: Int\n}\n\npub choice Load {\n    Full(b: Box)\n}\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(path,
            "use goods\n\nrecord Own {\n    n: Int\n}\n\nfn count(own: Own, mut loads: List<goods.Load>) -> Int\n    requires loads.length > 0\n    ensures result == 0\n{\n    return loads.length\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult generated = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--generated").ConfigureAwait(false);
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
        Check.Contains("var loads: List<goods.Load> = [goods.Full(b: goods.Box(n: 0))]\n    let _ = count(Own(n: 0), mut loads)", saved);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "test", "app.agni").ConfigureAwait(false);
        Check.Contains("count broke its promise ensures result == 0", again.Output);
    }

    private static async Task A_second_run_does_not_save_the_same_test_twice(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-twice");
        string path = await CopyAsync(kit, "tested-broken.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult first = await kit.AgniAsync(cancellationToken, "test", "tested-broken.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, first.ExitCode, "first run");
        string saved = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult second = await kit.AgniAsync(cancellationToken, "test", "tested-broken.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, second.ExitCode, "the function is still broken");
        Check.Contains("already saved as a test in tested-broken.agni", second.Output);
        Check.Equal(saved, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "file unchanged");
    }

    [Test]
    private static Task The_generated_command_reports_eligible_functions_and_refusals(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("JSON function results", Json_lists_each_function_and_its_promises_and_skips_functions_that_call_dotnet),
                ("type rules without requires lines", Reports_type_rules_without_requires_lines),
                ("nothing could be tested", static async token =>
                {
                    using TestKit kit = TestKit.Open("generated-nothing");
                    await File.WriteAllTextAsync(Path.Combine(kit.Folder, "shout.agni"),
                        "foreign \"System.String\" {\n    fn Concat(first: Text, second: Text) -> Text\n}\n\nfn shout(t: Text) -> Text\n    ensures result.length >= 0\n{\n    return Concat(t, \"!\")\n}\n", token).ConfigureAwait(false);
                    ProcessResult json = await kit.AgniAsync(token, "test", "shout.agni", "--generated", "--json").ConfigureAwait(false);
                    Check.Equal(0, json.ExitCode, "exit code: " + json.Output + json.Error);
                    using JsonDocument doc = JsonDocument.Parse(json.Output);
                    Check.Equal("nothing-tested", doc.RootElement.GetProperty("status").GetString(), "status");
                    ProcessResult text = await kit.AgniAsync(token, "test", "shout.agni", "--generated").ConfigureAwait(false);
                    Check.Equal(0, text.ExitCode, "exit code: " + text.Output + text.Error);
                    Check.Contains("\nNothing was tested. The lines above say why.\n", text.Output);
                }),
                ("a saved input of types from another file names that file", A_saved_input_names_the_file_of_its_types),
                ("errors and name filter", A_file_with_mistakes_runs_nothing_and_a_name_filter_is_not_built_yet),
            ], cancellationToken);

    private static async Task Reports_type_rules_without_requires_lines(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-type-rules");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "rules.agni"), """
            type Quantity = Int where value >= 1 and value <= 10
            record Line {
                quantity: Quantity
            }

            fn quantity(line: Line) -> Int
                ensures result == line.quantity
            {
                return line.quantity
            }
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "rules.agni", "--generated").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        Check.Contains("more did not meet its type rules", result.Output);
        Check.DoesNotContain("requires lines", result.Output);
    }

    private static async Task Json_lists_each_function_and_its_promises_and_skips_functions_that_call_dotnet(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-json");
        string path = await CopyAsync(kit, "tested-correct.agni", cancellationToken).ConfigureAwait(false);
        string before = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "tested-correct.agni", "--generated", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Output + result.Error);
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("passed", root.GetProperty("status").GetString(), "status");
        Check.True(root.GetProperty("generated").GetBoolean(), "generated");
        Check.Equal(1, root.GetProperty("seed").GetInt32(), "seed");
        Check.Equal(1, root.GetProperty("tested").GetInt32(), "tested");
        Check.Equal(1, root.GetProperty("notTested").GetInt32(), "not tested");
        JsonElement[] functions = [.. root.GetProperty("functions").EnumerateArray()];
        Check.SameItems(["larger not-tested", "clamp tested"], functions.Select(static f => f.GetProperty("name").GetString() + " " + f.GetProperty("outcome").GetString()), "functions");
        Check.Contains(".NET", functions[0].GetProperty("reason").GetString()!);
        Check.SameItems(["requires low <= high", "ensures result >= low and result <= high"], functions[1].GetProperty("promises").EnumerateArray().Select(static p => p.GetString()), "promises");
        Check.Equal(100, functions[1].GetProperty("inputsTried").GetInt32(), "inputs");
        Check.Equal(before, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "nothing is saved when nothing is broken");
    }

    private static async Task A_file_without_ensures_lines_has_no_generated_tests(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-none");
        await CopyAsync(kit, "tested-none.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "tested-none.agni", "--generated").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Equal("tested-none.agni has no function with an ensures line or a range fit check, so no generated tests ran.\nmain was not called.\n", result.Output, "message");
        ProcessResult json = await kit.AgniAsync(cancellationToken, "test", "tested-none.agni", "--generated", "--json").ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal("no-tests", doc.RootElement.GetProperty("status").GetString(), "status");
    }

    private static async Task A_file_with_mistakes_runs_nothing_and_a_name_filter_is_not_built_yet(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generated-refused");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "bad.agni"), "fn f(x: Int) -> Int\n    ensures result == x\n{\n    return y\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult bad = await kit.AgniAsync(cancellationToken, "test", "bad.agni", "--generated", "--json").ConfigureAwait(false);
        Check.Equal(1, bad.ExitCode, "exit code");
        using (JsonDocument doc = JsonDocument.Parse(bad.Output))
        {
            Check.Equal("not-built", doc.RootElement.GetProperty("status").GetString(), "status");
        }

        await CopyAsync(kit, "tested-broken.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult filtered = await kit.AgniAsync(cancellationToken, "test", "tested-broken.agni", "withdraw", "--generated").ConfigureAwait(false);
        Check.Equal(3, filtered.ExitCode, "exit code");
        Check.Contains("with a name filter is not built yet", filtered.Error);
    }
}
