using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class VerifyCliTests
{
    private const string Shop =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n\n"
        + "fn less(amount: Int) -> Int\n    ensures result > amount\n{\n    return amount - 1\n}\n\n"
        + "fn main() {\n    print(\"{add_fee(5)}\")\n}\n";

    [Test(Smoke = true)]
    private static Task Verify_promise_output_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text verdicts", Verify_lists_each_promise_with_its_verdict),
                ("JSON verdicts", Verify_writes_json),
                ("invalid source", Verify_of_a_file_with_errors_proves_nothing),
                ("asserts in functions", Verify_lists_each_assert_in_a_function_with_its_verdict),
                ("range fit verdicts", async token =>
                {
                    using CliKit kit = CliKit.Open("f19-range-fits");
                    (string Name, string Body, string Verdict)[] rows =
                    [
                        ("returns", "fn f(n: Int) -> Qty { return n }", "Broken"),
                        ("arguments", "fn take(q: Qty) -> Int { return q }\nfn f(n: Int) -> Int { return take(n) }", "Broken"),
                        ("fields", "record Line { qty: Qty }\nfn f(n: Int) -> Line { return Line(qty: n) }", "Broken"),
                        ("list items", "fn f(n: Int) -> List<Qty> { return [n] }", "Broken"),
                        ("variables", "fn f(n: Int) -> Int { var q: Qty = 1\n q = n\n return q }", "Broken"),
                        ("inside an ensures", "fn take(q: Qty) -> Int { return q }\nfn f(n: Int) -> Int\n    ensures result == take(n)\n{ return n }", "Broken"),
                        ("guarded returns", "fn f(n: Int) -> Qty\n    requires n >= 1 and n <= 10\n{ return n }\nfn main() { print(\"{f(1)}\") }", "Proved"),
                        ("unknown result", "fn f(give: fn() -> Int) -> Qty { return give() }", "not sure"),
                    ];

                    foreach (var row in rows)
                    {
                        bool proved = row.Verdict == "Proved";
                        await kit.WriteAsync("fits.agni", "type Qty = Int where value >= 1 and value <= 10\n" + row.Body + "\n", token).ConfigureAwait(false);
                        ProcessResult result = await kit.AgniAsync(token, "verify", "fits.agni", "--all-proved", "--json").ConfigureAwait(false);
                        Check.Equal(proved ? 0 : 1, result.ExitCode, row.Name + ": " + result.Output + result.Error);
                        using JsonDocument document = JsonDocument.Parse(result.Output);
                        JsonElement fit = document.RootElement.GetProperty("rangeFits").EnumerateArray()
                            .Single(f => f.GetProperty("function").GetString() == "f");
                        Check.Equal("Qty", fit.GetProperty("type").GetString(), row.Name);
                        Check.Equal(row.Verdict, fit.GetProperty("verdict").GetString(), row.Name);
                        Check.Equal(proved, document.RootElement.GetProperty("allProved").GetBoolean(), row.Name);
                    }
                }),
                ("range fits in additional source sites", async token =>
                {
                    using CliKit kit = CliKit.Open("f19-fit-sites");
                    const string qty = "type Qty = Int where value >= 1 and value <= 10\n";
                    const string take = "fn take(q: Qty) -> Int\n    ensures result == q\n{ return q }\n";
                    (string Name, string Source, string Owner, string Type, string Verdict)[] rows =
                    [
                        ("Float", "type Prob = Float where value >= 0.0 and value <= 1.0\nfn f(n: Float) -> Prob { return n }", "f", "Prob", "Broken"),
                        ("Text", "type Short = Text where value.length <= 3\nfn f() -> Short { var text = \"four\"\n return text }", "f", "Short", "Broken"),
                        ("compound assignment", qty + "fn f(n: Int) -> Int\n requires n >= 0 and n <= 10\n{ var q: Qty = 1\n q += n\n return q }", "f", "Qty", "Broken"),
                        ("parallel", qty + take + "async fn f(n: Int) -> Int\n requires n >= 1 and n <= 10\n ensures result == n + 1\n{ let (a, b) = await parallel { take(n), 1 }\n return a + b }", "f", "Qty", "Proved"),
                        ("lambda", qty + "fn f() -> fn(Int) -> Qty { return fn(n: Int) -> Qty { return n } }", "the function value made on line 2", "Qty", "Broken"),
                        ("test block", qty + "test \"fit replay\" { var n = 0\n let q: Qty = n\n print(\"{q}\") }", "test \"fit replay\"", "Qty", "Broken"),
                        ("quantified promise", qty + take + "fn f() -> Int\n ensures forall k in 1..4: take(k) >= 1\n{ return 1 }", "f", "Qty", "Proved"),
                        ("unobserved interface promise", qty + take + "interface Meter {\n fn read(n: Int) -> Int\n ensures result == take(n)\n}", "Meter.read", "Qty", "not sure"),
                        ("requires screening", qty + take + "fn f(n: Int) -> Int\n requires n <= 0\n requires take(n) <= 10\n{ return n }", "f", "Qty", "Broken"),
                    ];

                    foreach (var row in rows)
                    {
                        await kit.WriteAsync("sites.agni", row.Source + "\n", token).ConfigureAwait(false);
                        ProcessResult run = await kit.AgniAsync(token, "verify", "sites.agni", "--json").ConfigureAwait(false);
                        Check.Equal(row.Verdict == "Broken" ? 1 : 0, run.ExitCode, row.Name + " " + run.Output + run.Error);
                        using JsonDocument json = JsonDocument.Parse(run.Output);
                        JsonElement root = json.RootElement;
                        JsonElement fit = root.GetProperty("rangeFits").EnumerateArray()
                            .Single(f => f.GetProperty("function").GetString() == row.Owner && f.GetProperty("verdict").GetString() == row.Verdict);
                        Check.Equal(row.Type, fit.GetProperty("type").GetString(), row.Name);
                        if (row.Name == "parallel")
                        {
                            JsonElement ensures = root.GetProperty("promises").EnumerateArray()
                                .Single(p => p.GetProperty("function").GetString() == "f" && p.GetProperty("kind").GetString() == "ensures");
                            Check.Equal("Proved", ensures.GetProperty("verdict").GetString(), row.Name);
                        }

                        if (row.Name == "test block")
                        {
                            Check.Contains("when the test is run", fit.GetProperty("reason").GetString()!);
                        }
                    }
                }),
                ("for counters and rounding display", async token =>
                {
                    using CliKit kit = CliKit.Open("f19-fit-display");
                    await kit.WriteAsync("display.agni", "fn f(x: Float) -> Int {\n for i in 0..3 { print(\"{i}\") }\n return x.round()\n}\n", token).ConfigureAwait(false);
                    ProcessResult run = await kit.AgniAsync(token, "verify", "display.agni", "--json").ConfigureAwait(false);
                    using JsonDocument json = JsonDocument.Parse(run.Output);
                    JsonElement root = json.RootElement;
                    Check.Equal(".round()", root.GetProperty("arithmetic").EnumerateArray().Single().GetProperty("operation").GetString(), run.Output);
                    Check.Equal(0, root.GetProperty("rangeFits").GetArrayLength(), "empty fit array");
                }),
            ],
            cancellationToken);

    private static async Task Verify_lists_each_promise_with_its_verdict(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-verify");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
        Check.Contains("shop.agni: 2 of 3 promises proved, 1 broken; 1 of 2 arithmetic checks proved, 1 broken.", result.Output);
        Check.Contains("Proved    add_fee  ensures result > amount", result.Output);
        Check.Contains("Broken    less  ensures result > amount\n          at the return on line 11, column 5 it fails when run with amount = 0", result.Output);
        Check.Contains("Proved    add_fee  '+' at line 5, column 19 cannot overflow", result.Output);
        Check.Contains("Broken    less  '-' at line 11, column 19 cannot overflow", result.Output);
    }

    private static async Task Verify_writes_json(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-verify-json");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement root = document.RootElement;
        Check.Equal("verify", root.GetProperty("command").GetString(), "command");
        Check.Equal("verified", root.GetProperty("status").GetString(), "status");
        JsonElement first = root.GetProperty("promises")[0];
        Check.Equal("add_fee", first.GetProperty("function").GetString(), "function");
        Check.Equal("requires", first.GetProperty("kind").GetString(), "kind");
        Check.Equal("Proved", first.GetProperty("verdict").GetString(), "verdict");
        JsonElement less = root.GetProperty("promises")[2];
        Check.Equal("Broken", less.GetProperty("verdict").GetString(), "verdict of less (F20 replays the case the prover could not rule out)");
        Check.Equal(9, less.GetProperty("line").GetInt32(), "line of the promise");
        Check.Equal(2, root.GetProperty("arithmetic").GetArrayLength(), "two operations");
    }

    private const string Asserts =
        "fn follows(x: Int) -> Int\n    requires x > 5\n{\n    assert x > 3\n    return x\n}\n\n"
        + "fn wrong(x: Int) -> Int\n    requires x >= 0 and x <= 100\n{\n    assert x != 42\n    return x\n}\n\n"
        + "fn beyond(a: Int, b: Int) -> Int\n    requires a >= 1 and a <= 1000 and b >= 1 and b <= 1000\n{\n    assert a * a != 2 * b * b\n    return a\n}\n\n"
        + "fn counted(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    while i < n\n        invariant i >= 0 and i <= n\n        decreases n - i\n    {\n        assert i < n\n        i = i + 1\n    }\n    assert i == n\n    return i\n}\n\n"
        + "test \"in a test\" {\n    assert follows(6) == 6\n}\n";

    private static async Task Verify_lists_each_assert_in_a_function_with_its_verdict(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-verify-asserts");
        await kit.WriteAsync("asserts.agni", Asserts, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "asserts.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "a Broken assert fails verify. " + result.Error);
        Check.Contains("; 3 of 5 asserts proved, 1 broken.", result.Output);
        Check.Contains("Proved    follows  assert x > 3 at line 4, column 5\n", result.Output);
        Check.Contains("Broken    wrong  assert x != 42 at line 11, column 5\n          it fails when run with x = 42\n          Agni stopped the program: assert failed in x != 42 at asserts.agni:11:5", result.Output);
        Check.Contains("not sure  beyond  assert a * a != 2 * b * b at line 18, column 5\n", result.Output);
        Check.Contains("Proved    counted  assert i < n at line 30, column 9\n", result.Output);
        Check.Contains("Proved    counted  assert i == n at line 33, column 5\n", result.Output);
        Check.DoesNotContain("assert follows(6) == 6", result.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "verify", "asserts.agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(json.Output);
        JsonElement asserts = document.RootElement.GetProperty("asserts");
        Check.Equal(5, asserts.GetArrayLength(), "the four functions' asserts, none from the test");
        Check.Equal("Broken", asserts[1].GetProperty("verdict").GetString(), "verdict of wrong's assert");
        Check.Equal("x != 42", asserts[1].GetProperty("text").GetString(), "text of wrong's assert");
        Check.Equal("42", asserts[1].GetProperty("counterexample").GetProperty("inputs")[0].GetProperty("value").GetString(), "failing input");
        Check.Equal("not sure", asserts[2].GetProperty("verdict").GetString(), "verdict of beyond's assert");
        Check.Equal(false, document.RootElement.GetProperty("allProved").GetBoolean(), "allProved counts asserts");
    }

    private static async Task Verify_of_a_file_with_errors_proves_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-verify-errors");
        await kit.WriteAsync("bad.agni", "fn f() -> Int {\n    return nope\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "bad.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains("Promises are proved once the file has no errors.", result.Error);
        ProcessResult bounded = await kit.AgniAsync(cancellationToken, "verify", "bad.agni", "--bounded", "3").ConfigureAwait(false);
        Check.Equal(1, bounded.ExitCode, "--bounded proves nothing either while the file has errors");
    }

    [Test]
    private static Task Proof_summaries_in_check_and_contracts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check count", Check_says_how_many_promises_were_proved),
                ("contract sheet", The_contract_sheet_shows_proved_promises),
            ],
            cancellationToken);

    private static async Task Check_says_how_many_promises_were_proved(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-check");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Promises: 2 of 3 promises proved, 1 broken; 1 of 2 arithmetic checks proved, 1 broken. agni verify gives the reasons.", result.Output);
        await kit.WriteAsync("plain.agni", "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "check", "plain.agni").ConfigureAwait(false);
        Check.DoesNotContain("Promises:", plain.Output);
    }

    private static async Task The_contract_sheet_shows_proved_promises(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-sheet");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
        Check.Contains("\"verdict\": \"Proved\"", result.Output);
        Check.Contains("\"verdict\": \"Guarded\"", result.Output);
    }
}
