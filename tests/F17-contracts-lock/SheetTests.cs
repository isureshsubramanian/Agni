using System.Text.Json;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class SheetTests
{
    [Test(Smoke = true)]
    private static Task Contract_sheets_describe_valid_files(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("sample sheets", The_contracts_command_renders_sample_sheets),
                ("function contracts", The_sheet_describes_function_contracts),
                ("errors suppress the sheet", A_file_with_errors_gets_no_sheet),
                ("reachable type facts", TypeFactsTests.The_sheet_lists_reachable_type_facts),
            ], cancellationToken);

    private static async Task The_contracts_command_renders_sample_sheets(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("sample text", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-sheets");
                foreach (string name in (string[])["contracts-shop", "contracts-trust"])
                {
                    await CopySampleAsync(kit, name + ".agni", rowToken).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(rowToken, "contracts", name + ".agni").ConfigureAwait(false);
                    string expected = (await File.ReadAllTextAsync(SamplePath(name + ".sheet.txt"), rowToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
                    Check.Equal(0, result.ExitCode, name + " exit code");
                    Check.Equal(string.Empty, result.Error, name + " standard error");
                    Check.Equal(expected, result.Output, name + " sheet");
                }

                Check.SameItems(["contracts-shop.agni", "contracts-trust.agni"], kit.FileNames(), "the sheet writes nothing");
            }),
            ("sample JSON", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-json");
                await CopySampleAsync(kit, "contracts-trust.agni", rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "contracts-trust.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code");
                Check.Equal(string.Empty, result.Error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                JsonElement root = doc.RootElement;
                Check.Equal("contracts", root.GetProperty("command").GetString(), "command");
                Check.Equal("listed", root.GetProperty("status").GetString(), "status");
                Check.Equal(1, root.GetProperty("sheetVersion").GetInt32(), "sheet version");
                JsonElement function = root.GetProperty("functions")[0];
                Check.Equal("larger_size", function.GetProperty("name").GetString(), "name");
                Check.Equal("fn larger_size(a: Int, b: Int) -> Int", function.GetProperty("header").GetString(), "header");
                JsonElement promise = function.GetProperty("promises")[1];
                Check.Equal("ensures", promise.GetProperty("kind").GetString(), "kind");
                Check.Equal("ensures result >= 0", promise.GetProperty("text").GetString(), "text");
                Check.Equal("Guarded", promise.GetProperty("verdict").GetString(), "verdict");
                Check.Equal("the result is at least 0", promise.GetProperty("reading").GetString(), "reading");
                Check.Equal(2, root.GetProperty("foreign").GetArrayLength(), "bindings");
                Check.Equal("System.Math.Abs", root.GetProperty("foreign")[1].GetProperty("name").GetString(), "binding name");
                Check.Equal(2, root.GetProperty("assumptionCount").GetInt32(), "assumption count");
                Check.Contains("\"text\": \"requires a >= -1000 and a <= 1000\"", result.Output);
            }),
            ("hidden bodies", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-no-body");
                string text = await CopySampleAsync(kit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "contracts-shop.agni").ConfigureAwait(false);
                Check.True(text.Contains("return quantity * unit_price_cents", StringComparison.Ordinal), "the sample has a body");
                foreach (string body in (string[])["return quantity", "balance -= amount", "if n < low", "print(", "var account"])
                {
                    Check.DoesNotContain(body, result.Output);
                }
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task The_sheet_describes_function_contracts(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("intent lines", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = Sheet(Note + " File notes, not about half.\n\n" + Note + " Halves a number.\n" + Note + " Rounds down.\n" + Halving);
                Check.SameItems([Note + " Halves a number.", Note + " Rounds down."], sheet.Functions[0].Intent, "intent lines");
                Check.Equal(0, Sheet(Halving).Functions[0].Intent.Count, "no intent line");
            }),
            ("record method", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = Sheet("record Counter {\n    count: Int\n\n    mut fn bump()\n        ensures count == old(count) + 1\n    {\n        count += 1\n    }\n}\n");
                Check.Equal("Counter.bump", sheet.Functions[0].Name, "name");
                Check.Equal("mut fn bump()", sheet.Functions[0].Header, "header");
                Check.Equal("Needs: nothing. Guarantees: count is count before the call plus 1.", sheet.Functions[0].Reading, "reading");
            }),
            ("keeper method", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = Sheet("keeper Stock {\n    var on_hand: Int\n    invariant on_hand >= 0\n\n    fn left() -> Int\n        ensures result >= 0\n    {\n        return on_hand\n    }\n}\n");
                Check.Equal("Stock.left", sheet.Functions[0].Name, "keeper method name");
                Check.Equal("fn left() -> Int", sheet.Functions[0].Header, "keeper method header");
                Check.Equal(1, sheet.KeeperRules.Count, "keeper rule also included");
            }),
            ("function without promises", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = Sheet("fn seven() -> Int {\n    return 7\n}\n");
                Check.Equal("fn seven() -> Int", sheet.Functions[0].Header, "header");
                Check.Equal("Needs: nothing. Guarantees: nothing.", sheet.Functions[0].Reading, "reading");
                Check.Equal(0, sheet.AssumptionCount, "nothing on trust");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_file_with_errors_gets_no_sheet(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-errors");
        await kit.WriteAsync("broken.agni", "fn half(n: Int) -> Int\n    ensures result == nope\n{\n    return n / 2\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "broken.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "no sheet");
        Check.Contains("error AGNI2001", result.Error);
        Check.Contains("broken.agni: 1 error. The contract sheet is listed once the file has no errors.", result.Error);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "contracts", "broken.agni", "--json").ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "json status");
    }

    [Test]
    private static async Task The_help_of_contracts_says_how_a_person_approves(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-help");
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "--help").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Status: works on one .agni file", result.Output);
        Check.Contains("name.baseline.json", result.Output);
    }
}
