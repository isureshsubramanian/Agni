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
    private static async Task Verify_shows_the_broken_promise_with_its_inputs_and_stop(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-verify");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "a broken promise is still checked at run time and does not fail the command (D-26). " + result.Error);
        Check.Contains("shop.agni: 3 of 4 promises proved, 1 broken; 2 of 2 overflow checks proved.", result.Output);
        Check.Contains(
            "Broken    less  ensures result > amount\n          at the return on line 12, column 5 it fails when run with amount = 1\n          Agni stopped the program: less broke its promise ensures result > amount at shop.agni:12:5\n",
            result.Output);
    }

    [Test]
    private static async Task Verify_json_carries_the_counterexample(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-verify-json");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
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
    private static async Task Check_counts_broken_promises_on_its_promise_line(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-check");
        await kit.WriteAsync("shop.agni", Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "an unproved or broken promise never blocks (D-26). " + result.Error);
        Check.Contains("Promises: 3 of 4 promises proved, 1 broken; 2 of 2 overflow checks proved. agni verify gives the reasons.", result.Output);
    }

    [Test]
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
    private static async Task The_inputs_also_fail_in_the_compiled_program(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f20-compiled");
        await kit.WriteAsync("shop.agni", Shop + "\ntest \"less with the counterexample\" {\n    let _ = less(1)\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "the test with the counterexample fails. " + result.Output + result.Error);
        Check.Contains("less broke its promise ensures result > amount at shop.agni:12:5", result.Output + result.Error);
    }
}
