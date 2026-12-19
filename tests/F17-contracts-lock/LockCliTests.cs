using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class LockCliTests
{
    private static async Task<string> ApproveAsync(CliKit kit, string name, CancellationToken cancellationToken)
    {
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", name + ".agni", "--json").ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, "the sheet is listed");
        await kit.WriteAsync(name + ".baseline.json", sheet.Output, cancellationToken).ConfigureAwait(false);
        return sheet.Output;
    }

    [Test(Smoke = true)]
    private static async Task Check_refuses_a_changed_promise_until_a_person_saves_the_new_sheet(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-flow");
        string text = await CopySampleAsync(kit, "contracts-shop.agni", cancellationToken).ConfigureAwait(false);
        await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "check", "contracts-shop.agni").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, "the approved file passes");

        await kit.WriteAsync("contracts-shop.agni", text.Replace("ensures result == (age >= 18)", "ensures result == (age > 18)", StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", "contracts-shop.agni").ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "refused");
        Check.Contains("contracts-shop.agni:28:5: error AGNI3040: This promise of is_adult changed since a person approved it: it was 'ensures result == (age >= 18)' and is now 'ensures result == (age > 18)'.", refused.Error);
        Check.Contains("contracts-shop.agni: 1 error.", refused.Error);

        await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "check", "contracts-shop.agni").ConfigureAwait(false);
        Check.Equal(0, again.ExitCode, "passes once the new sheet is saved as the baseline");
    }

    [Test]
    private static async Task Build_refuses_a_new_foreign_binding_and_writes_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-build");
        string text = await CopySampleAsync(kit, "contracts-shop.agni", cancellationToken).ConfigureAwait(false);
        await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("contracts-shop.agni", Maths + text, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "contracts-shop.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "refused");
        Check.Contains("error AGNI3044: The .NET binding System.Math.Max (fn Max(a: Int, b: Int) -> Int) is not approved yet.", result.Error);
        Check.True(!result.Error.Contains("AGNI3045", StringComparison.Ordinal), "the raised count is only a follow-on of the binding");
        Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
    }

    [Test]
    private static async Task Run_refuses_in_json_with_the_lock_diagnostics(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-run");
        string text = await CopySampleAsync(kit, "contracts-shop.agni", cancellationToken).ConfigureAwait(false);
        await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("contracts-shop.agni", text.Replace("    requires people > 0\n", "    requires people > 1\n", StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "contracts-shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "refused");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("not-built", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal("AGNI3040", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "code");
        Check.Equal(string.Empty, doc.RootElement.TryGetProperty("output", out JsonElement output) ? output.GetString() : string.Empty, "nothing ran");
    }

    [Test]
    private static async Task A_broken_baseline_file_refuses_everything(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-broken");
        await CopySampleAsync(kit, "contracts-trust.agni", cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, "contracts-trust.agni");
        byte[] before = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        foreach (string baseline in new[] { "{ \"functions\": [", """{"sheetVersion":1,"functions":[{"name":"\uD800"}],"assumptionCount":0}""" })
        {
            await kit.WriteAsync("contracts-trust.baseline.json", baseline, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "contracts-trust.agni").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, "refused");
            Check.Contains("contracts-trust.agni:1:1: error AGNI3046: The baseline contracts-trust.baseline.json cannot be used: it is not valid JSON", result.Error);
            ProcessResult edit = await kit.AgniAsync(cancellationToken, "edit", "contracts-trust.agni",
                "replace-line", "--fn", "larger_size", "--line", "2", "--text", "ensures result >= 1").ConfigureAwait(false);
            Check.Equal(1, edit.ExitCode, "edit refused");
            Check.Equal(result.Error.Split('\n')[0], edit.Error.Split('\n')[0], "the same lock diagnostic");
            byte[] after = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            Check.True(before.AsSpan().SequenceEqual(after), "the source bytes are unchanged");
        }
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", "contracts-trust.agni").ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, "the sheet itself is still listed, so a person can approve it");
    }
}
