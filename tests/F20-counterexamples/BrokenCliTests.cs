using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Replayed;

internal static class BrokenCliTests
{
    private const string Shop =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n\n"
        + "fn less(amount: Int) -> Int\n    requires amount > 0 and amount < 100\n    ensures result > amount\n{\n    return amount - 1\n}\n\n"
        + "fn main() {\n    print(\"{add_fee(5)} {less(5)}\")\n}\n";

    [Test(Smoke = true)]
    private static Task Verify_counterexample_output(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text counterexample", Verify_shows_the_broken_promise_with_its_inputs_and_stop),
                ("JSON counterexample", Verify_json_carries_the_counterexample),
                ("record comparisons in a body and its helpers", static async token =>
                {
                    using CliKit kit = CliKit.Open("record-search");
                    const string Record = "record Box { a: Float, c: Float }\n";
                    foreach (var (condition, helpers) in new[]
                    {
                        ("b.a == 7.125 and b.c == 3.25", ""),
                        ("hits(b)", "fn hits(b: Box) -> Bool { return b.a == 7.125 }\n"),
                    })
                    {
                        await kit.WriteAsync("record.agni", Record + helpers + "fn f(b: Box) -> Int\n    ensures result == 0\n{\n    if " + condition + " { return 1 }\n    return 0\n}\n", token).ConfigureAwait(false);
                        ProcessResult result = await kit.AgniAsync(token, "verify", "record.agni", "--compiled", "--no-cache").ConfigureAwait(false);
                        Check.Equal(1, result.ExitCode, condition + " " + result.Output + result.Error);
                        Check.Contains("Broken", result.Output);
                    }
                }),
                ("unconfirmed search preview and count", static async token =>
                {
                    using CliKit kit = CliKit.Open("f20-search-preview");
                    await kit.WriteAsync("search.agni", """
                        fn bump(n: Int) -> Int
                            requires n >= 0 and n <= 7
                            ensures result >= n
                        { return n + 1 }

                        fn use_bump(n: Int) -> Int
                            requires n >= 0 and n <= 7
                            ensures result > n
                        { return bump(n) }
                        """, token).ConfigureAwait(false);
                    const string note = "a search also ran use_bump with (n = 0), (n = 1), (n = 2), (n = 3), (n = 4) (3 more) and did not confirm a break";
                    ProcessResult text = await kit.AgniAsync(token, "verify", "search.agni").ConfigureAwait(false);
                    string unwrapped = string.Join(' ', text.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    Check.Contains(note, unwrapped);

                    ProcessResult json = await kit.AgniAsync(token, "verify", "search.agni", "--json").ConfigureAwait(false);
                    using JsonDocument document = JsonDocument.Parse(json.Output);
                    JsonElement promise = document.RootElement.GetProperty("promises").EnumerateArray()
                        .Single(static item => item.GetProperty("text").GetString() == "ensures result > n");
                    Check.Contains(note, promise.GetProperty("reason").GetString() ?? string.Empty);
                    Check.Equal(8, promise.GetProperty("searchInputCount").GetInt32(), "inputs run after screening");
                }),
            ],
            cancellationToken);

    private static async Task Verify_shows_the_broken_promise_with_its_inputs_and_stop(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-verify");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
        Check.Contains("shop.agni: 3 of 4 promises proved, 1 broken; 2 of 2 arithmetic checks proved.", result.Output);
        Check.Contains(
            "Broken    less  ensures result > amount\n          at the return on line 12, column 5 it fails when run with amount = 1\n          Agni stopped the program: less broke its promise ensures result > amount at shop.agni:12:5\n",
            result.Output);
    }

    private static async Task Verify_json_carries_the_counterexample(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-verify-json");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement less = document.RootElement.GetProperty("promises")[3];
        Check.Equal("ensures result > amount", less.GetProperty("text").GetString(), "text");
        Check.Equal("Broken", less.GetProperty("verdict").GetString(), "verdict");
        JsonElement found = less.GetProperty("counterexample");
        Check.Equal("less", found.GetProperty("function").GetString(), "function");
        JsonElement input = found.GetProperty("inputs")[0];
        Check.Equal("amount", input.GetProperty("name").GetString(), "input name");
        Check.Equal("1", input.GetProperty("value").GetString(), "input value");
        Check.Equal("Agni stopped the program: less broke its promise ensures result > amount at shop.agni:12:5", found.GetProperty("stop").GetString(), "stop");
        JsonElement proved = document.RootElement.GetProperty("promises")[1];
        Check.True(!proved.TryGetProperty("counterexample", out _), "a proved promise has no counterexample");
    }

    [Test]
    private static Task Counterexample_summaries(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check count", Check_counts_broken_promises_on_its_promise_line),
                ("contract sheet", The_contract_sheet_shows_the_inputs_that_break_a_promise),
            ],
            cancellationToken);

    private static async Task Check_counts_broken_promises_on_its_promise_line(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-check");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "an unproved or broken promise never blocks (D-26). " + result.Error);
        Check.Contains("Promises: 3 of 4 promises proved, 1 broken; 2 of 2 arithmetic checks proved. agni verify gives the reasons.", result.Output);
    }

    private static async Task The_contract_sheet_shows_the_inputs_that_break_a_promise(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-contracts");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult text = await kit.AgniAsync(cancellationToken, "contracts", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, text.ExitCode, "exit code. " + text.Error);
        Check.Contains("       ensures result > amount\n         Broken: fails when run as less with amount = 1\n", text.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "contracts", "shop.agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(json.Output);
        JsonElement less = document.RootElement.GetProperty("functions")[1].GetProperty("promises")[1];
        Check.Equal("Guarded", less.GetProperty("verdict").GetString(), "the run-time verdict stays Guarded");
        Check.Equal("less with amount = 1", less.GetProperty("broken").GetString(), "broken");
    }

    [Test]
    private static Task Confirmed_counterexample_use(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("compiled replay", The_inputs_also_fail_in_the_compiled_program),
                ("saving fixed inputs", Fixed_counterexamples_are_confirmed_and_collection_cases_can_be_saved),
            ],
            cancellationToken);

    private static async Task The_inputs_also_fail_in_the_compiled_program(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-compiled");
        await kit.WriteAsync("shop.agni", Shop + "\ntest \"less with the counterexample\" {\n    let _ = less(1)\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "the test with the counterexample fails. " + result.Output + result.Error);
        Check.Contains("less broke its promise ensures result > amount at shop.agni:12:5", result.Output + result.Error);
    }

    private static async Task Fixed_counterexamples_are_confirmed_and_collection_cases_can_be_saved(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Folder, string File, string Output)[] cases =
        [
            ("nonempty map with range keys and nested values",
                """
                type Key = Int where value >= 1 and value <= 9
                type Quantity = Int where value >= 1 and value <= 9

                record Order {
                    quantity: Quantity
                }

                fn measure(items: Map<Key, List<Order>>) -> Int
                    requires items.contains(7)
                    ensures result == -1
                {
                    return items.length
                }
                """,
                "map-nested", "map.agni", "it fails when run with items = ["),
            ("nonempty range set",
                """
                type Key = Int where value >= 1 and value <= 9

                fn measure(items: Set<Key>) -> Int
                    requires items.length == 2
                    ensures result == -1
                {
                    return items.length
                }
                """,
                "set-range", "set.agni", "it fails when run with items = Set([1, 2])"),
            ("fixed call",
                "fn root_floor(n: Int) -> Int\n    requires n >= 0\n{\n    return n / 2\n}\n\n" + "fn main() {\n    print(\"{root_floor(-1)}\")\n}\n",
                "d287-fixed-call", "root.agni", "Broken    root_floor  requires n >= 0\n          the call on line 8, column 13 in main fails when main() is run\n          Agni stopped the program: the caller broke the promise requires n >= 0 of root_floor at root.agni:8:13\n"),
            ("main overflow",
                "fn main() {\n    let big = 4_000_000_000\n    print(\"{big * big}\")\n}\n",
                "d289-main-overflow", "big.agni", "it overflows when main() is run\n          Agni stopped the program: whole-number overflow in 4000000000 * 4000000000 at big.agni:3:17\n"),
            ("test block",
                "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n\n" + "test \"uses g\" {\n    let y = g(-1)\n    assert y == -1\n}\n",
                "d270-test-block", "guard.agni", "Broken    g  requires x >= 0\n          the call on line 12, column 13 in test \"uses g\" fails when the test is run\n          Agni stopped the program: the caller broke the promise requires x >= 0 of g at guard.agni:12:13\n"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.WriteAsync(row.File, row.Source, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", row.File, "--save").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
                Check.Contains(row.Output, result.Output);
                Check.Contains("Compiled confirmation:", result.Output);
                string saved = await File.ReadAllTextAsync(Path.Combine(kit.Folder, row.File), cancellationToken).ConfigureAwait(false);
                if (row.File is "map.agni" or "set.agni")
                {
                    string argument = row.File == "set.agni" ? "Set([1, 2])" : result.Output
                        .Split('\n').Single(static line => line.Contains("it fails when run with items = [", StringComparison.Ordinal))
                        .Split("items = ", 2, StringSplitOptions.None)[1].TrimEnd();
                    Check.Contains("test \"measure verify failing input\" {\n    let _ = measure(" + argument + ")\n}", saved);
                }
                else
                {
                    Check.Equal(row.Source, saved, "the file is unchanged");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }
}
