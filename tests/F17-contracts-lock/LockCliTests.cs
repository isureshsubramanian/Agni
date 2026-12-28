using System.Text.Json;
using System.Text.Json.Nodes;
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

    private static Task Approved_descriptions_are_locked(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("approved intent", static async token =>
                {
                    using CliKit kit = CliKit.Open("f17-approved-intent");
                    const string function = "pub fn count() -> Int {\n    return 1\n}\n";
                    await kit.WriteAsync("app.agni", "// Gives a count.\n" + function, token).ConfigureAwait(false);
                    Check.Equal(0, (await kit.AgniAsync(token, "contracts", "app.agni", "--approve").ConfigureAwait(false)).ExitCode, "approved");
                    await kit.WriteAsync("app.agni", "// Gives a\n//   count.\n" + function, token).ConfigureAwait(false);
                    Check.Equal(0, (await kit.AgniAsync(token, "check", "app.agni").ConfigureAwait(false)).ExitCode, "wrapping");
                    await kit.WriteAsync("app.agni", "// Gives the stock count.\n" + function, token).ConfigureAwait(false);
                    var changed = await kit.AgniAsync(token, "check", "app.agni").ConfigureAwait(false);
                    Check.Equal(1, changed.ExitCode, "changed intent");
                    Check.Contains("Gives the stock count.", changed.Error);
                    var renewed = await kit.AgniAsync(token, "contracts", "app.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, renewed.ExitCode, renewed.Error);
                    Check.Contains("Gives a count.", renewed.Output);
                    Check.Contains("Gives the stock count.", renewed.Output);
                }),
            ], cancellationToken);

    private static async Task NoticedAsync(
        string folder, string changedFile, (string Name, string Text)[] files, string before, string after, string expected, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open(folder);
        foreach ((string name, string text) in files)
        {
            await kit.WriteAsync(name, text, cancellationToken).ConfigureAwait(false);
        }

        ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", "app.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approval.ExitCode, approval.Error);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "check", "app.agni").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Error);
        string changed = files.Single(file => file.Name == changedFile).Text.Replace(before, after, StringComparison.Ordinal);
        await kit.WriteAsync(changedFile, changed, cancellationToken).ConfigureAwait(false);
        ProcessResult weaker = await kit.AgniAsync(cancellationToken, "check", "app.agni").ConfigureAwait(false);
        Check.Equal(1, weaker.ExitCode, "the change is noticed: " + weaker.Output);
        Check.Contains(expected, weaker.Error);
    }

    [Test(Smoke = true)]
    private static Task Commands_enforce_the_approval_lock(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("approval repairs", ApprovalRepairTests.Approval_repairs),
                ("approved descriptions", Approved_descriptions_are_locked),
                ("approval required", Commands_apply_the_approval_lock),
                ("broken baseline", A_broken_baseline_file_refuses_everything),
                ("orphaned approvals", static async token =>
                {
                    using CliKit kit = CliKit.Open("f17-orphaned");
                    await kit.WriteAsync("app.agni", "fn main() {}\n", token).ConfigureAwait(false);
                    await kit.WriteAsync("gone.baseline.json", "{}", token).ConfigureAwait(false);
                    string[] commands = ["check", "build", "run", "audit"];
                    foreach (string command in commands)
                    {
                        ProcessResult result = await kit.AgniAsync(token, command, "app.agni").ConfigureAwait(false);
                        Check.Equal(1, result.ExitCode, command);
                        Check.Contains("AGNI3047", result.Error);
                        Check.Contains("gone.agni", result.Error);
                        Check.Contains("gone.baseline.json", result.Error);
                    }
                }),
                ("a broken promise of an interface is noticed", static token => NoticedAsync("f17-interface-verdict", "app.agni",
                    [("app.agni", "interface Priced {\n    fn price() -> Int\n        ensures result >= 10\n}\n\nrecord Mug: Priced {\n    fn price() -> Int {\n        return 25\n    }\n}\n\nfn main() {\n    let m = Mug\n    print(\"{m.price()}\")\n}\n")],
                    "return 25", "return 9", "AGNI3043", token)),
                ("a weaker type rule of another file is noticed through from", static token => NoticedAsync("f17-far-rule", "limits.agni",
                    [("limits.agni", "pub type Hundreds = Int where value >= 100 and value <= 1000\n"),
                        ("app.agni", "use limits\n\nfn fits(n: Int) -> Bool {\n    return match limits.Hundreds.from(n) {\n        Ok(_) => true\n        Err(_) => false\n    }\n}\n\nfn pay(n: Int) -> Int\n    requires n >= 100 and n <= 1000\n    ensures fits(result)\n{\n    return n\n}\n\nfn main() {\n    print(\"{pay(150)}\")\n}\n")],
                    ">= 100", ">= -9", "limits.Hundreds, which changed", token)),
                ("an older approval without the helpers of a type rule stays valid", static async token =>
                {
                    using CliKit kit = CliKit.Open("f17-older-rule");
                    await kit.WriteAsync("limits.agni", "fn enough(v: Int) -> Bool {\n    return v >= 100\n}\n\npub type Hundreds = Int where enough(value)\n", token).ConfigureAwait(false);
                    await kit.WriteAsync("app.agni", "use limits\n\nfn fits(n: Int) -> Bool {\n    return match limits.Hundreds.from(n) {\n        Ok(_) => true\n        Err(_) => false\n    }\n}\n\nfn pay(n: Int) -> Int\n    requires n >= 100\n    ensures fits(result)\n{\n    return n\n}\n\nfn main() {\n    print(\"{pay(150)}\")\n}\n", token).ConfigureAwait(false);
                    JsonNode sheet = JsonNode.Parse(await ApproveAsync(kit, "app", token).ConfigureAwait(false))!;
                    JsonArray helpers = sheet["functions"]!.AsArray().Single(f => (string?)f!["name"] == "pay")!["promises"]!.AsArray()[1]!["helpers"]!.AsArray();
                    Check.Equal("fits, limits.Hundreds, limits.enough", string.Join(", ", helpers.Select(static h => (string?)h!["name"])), "the helpers now");
                    helpers.RemoveAt(2);
                    helpers.RemoveAt(1);
                    await kit.WriteAsync("app.baseline.json", sheet.ToJsonString(), token).ConfigureAwait(false);
                    ProcessResult older = await kit.AgniAsync(token, "check", "app.agni").ConfigureAwait(false);
                    Check.Equal(0, older.ExitCode, older.Error);
                }),
                ("a promise of an interface in another file can be approved", static async token =>
                {
                    using CliKit kit = CliKit.Open("f17-far-interface");
                    const string rules = "// Has a size.\npub interface Sized {\n    // Gives the size.\n    fn size() -> Int\n        ensures result >= 1\n}\n";
                    await kit.WriteAsync("rules.agni", rules, token).ConfigureAwait(false);
                    await kit.WriteAsync("app.agni", "use rules\n\n// A mug.\npub record Mug: rules.Sized {\n    n: Int\n\n    // Gives the size.\n    pub fn size() -> Int {\n        return 1\n    }\n}\n\nfn main() {}\n", token).ConfigureAwait(false);
                    ProcessResult approval = await kit.AgniAsync(token, "contracts", "app.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, approval.ExitCode, approval.Error);
                    ProcessResult approved = await kit.AgniAsync(token, "check", "app.agni").ConfigureAwait(false);
                    Check.Equal(0, approved.ExitCode, approved.Error);
                    await kit.WriteAsync("rules.agni", rules.Replace(">= 1", ">= 0", StringComparison.Ordinal), token).ConfigureAwait(false);
                    ProcessResult weaker = await kit.AgniAsync(token, "check", "app.agni").ConfigureAwait(false);
                    Check.Equal(1, weaker.ExitCode, weaker.Error);
                    Check.Contains("AGNI3040", weaker.Error);
                }),
                ("source symlink", Source_symlink_uses_target_baseline),
                ("linked entry keeps its modules and build directory", static async token =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        return;
                    }

                    using CliKit kit = CliKit.Open("f17-link-modules");
                    Directory.CreateDirectory(Path.Combine(kit.Folder, "out"));
                    Directory.CreateDirectory(Path.Combine(kit.Folder, "target"));
                    const string prices = "// Gives the price.\npub fn price() -> Int {\n    return 2\n}\n";
                    await kit.WriteAsync("out/prices.agni", prices, token).ConfigureAwait(false);
                    await kit.WriteAsync("target/prices.agni", prices.Replace("2", "1", StringComparison.Ordinal), token).ConfigureAwait(false);
                    await kit.WriteAsync("target/main.agni", "use prices\n\nfn main() {\n    print(\"{prices.price()}\")\n}\n", token).ConfigureAwait(false);
                    File.CreateSymbolicLink(Path.Combine(kit.Folder, "out/main.agni"), "../target/main.agni");

                    ProcessResult run = await kit.AgniAsync(token, "run", "out/main.agni").ConfigureAwait(false);
                    Check.Equal(0, run.ExitCode, run.Error);
                    Check.Equal("2", run.Output.Trim(), "uses the entry directory");
                    ProcessResult build = await kit.AgniAsync(token, "build", "out/main.agni", "--msbuild").ConfigureAwait(false);
                    Check.Equal(0, build.ExitCode, build.Error);
                    Check.Contains("Built main.agni into out/bin/main.dll.", build.Output);
                }),
                ("all linked approvals are checked and updated", static async token =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        return;
                    }

                    using CliKit kit = CliKit.Open("f17-link-approvals");
                    string[] names = ["app", "hop", "target"];
                    foreach (string name in names)
                    {
                        Directory.CreateDirectory(Path.Combine(kit.Folder, name));
                        await kit.WriteAsync(name + "/a.agni", "fn cap(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\nfn main() {}\n", token).ConfigureAwait(false);
                        ProcessResult first = await kit.AgniAsync(token, "contracts", name + "/a.agni", "--approve").ConfigureAwait(false);
                        Check.Equal(0, first.ExitCode, first.Error);
                    }

                    for (int index = 0; index < names.Length - 1; index++)
                    {
                        string link = Path.Combine(kit.Folder, names[index], "a.agni");
                        File.Delete(link);
                        File.CreateSymbolicLink(link, "../" + names[index + 1] + "/a.agni");
                    }

                    await kit.WriteAsync("target/a.agni", "fn cap(n: Int) -> Int\n    ensures result >= 0\n{\n    return n\n}\n\nfn main() {}\n", token).ConfigureAwait(false);
                    ProcessResult refused = await kit.AgniAsync(token, "build", "app/a.agni").ConfigureAwait(false);
                    Check.Equal(1, refused.ExitCode, refused.Error);
                    Check.Contains("AGNI3040", refused.Error);
                    foreach (string name in names)
                    {
                        Check.Contains(name + "/a.baseline.json", refused.Error);
                    }

                    ProcessResult approval = await kit.AgniAsync(token, "contracts", "app/a.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, approval.ExitCode, approval.Error);
                    foreach (string name in names)
                    {
                        Check.Contains(name + "/a.baseline.json", approval.Output);
                        string baseline = await File.ReadAllTextAsync(Path.Combine(kit.Folder, name, "a.baseline.json"), token).ConfigureAwait(false);
                        using JsonDocument written = JsonDocument.Parse(baseline);
                        Check.Equal("ensures result >= 0", written.RootElement.GetProperty("functions")[0].GetProperty("promises")[0].GetProperty("text").GetString());
                    }
                }),
                ("damaged new-format and unparseable legacy promises", static async token =>
                {
                    using CliKit kit = CliKit.Open("f17-baseline-format");
                    await kit.WriteAsync("a.agni", "fn cap(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\nfn main() {}\n", token).ConfigureAwait(false);
                    string legacy = await ApproveAsync(kit, "a", token).ConfigureAwait(false);
                    ProcessResult approved = await kit.AgniAsync(token, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, approved.ExitCode, approved.Error);
                    string fresh = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "a.baseline.json"), token).ConfigureAwait(false);
                    string[] markers = ["checksPromiseText", "providerPromises", "text"];
                    foreach (string marker in markers)
                    {
                        JsonObject damaged = JsonNode.Parse(marker == "text" ? legacy : fresh)!.AsObject();
                        if (marker == "text")
                        {
                            damaged["functions"]![0]!["promises"]![0]!["text"] = "ensures result == ";
                        }
                        else
                        {
                            damaged.Remove(marker);
                        }

                        await kit.WriteAsync("a.baseline.json", damaged.ToJsonString(), token).ConfigureAwait(false);
                        ProcessResult check = await kit.AgniAsync(token, "check", "a.agni").ConfigureAwait(false);
                        Check.Equal(1, check.ExitCode, marker);
                        Check.Contains("AGNI3046", check.Error);
                    }
                }),
                ("key and text disagree", Promise_key_and_text_must_agree),
                ("approval in a read-only folder reports not-written", static async rowToken =>
                {
                    using (CliKit fileKit = CliKit.Open("f17-read-only-baseline"))
                    {
                        await CopySampleAsync(fileKit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                        await ApproveAsync(fileKit, "contracts-shop", rowToken).ConfigureAwait(false);
                        string baseline = Path.Combine(fileKit.Folder, "contracts-shop.baseline.json");
                        byte[] approved = await File.ReadAllBytesAsync(baseline, rowToken).ConfigureAwait(false);
                        File.SetAttributes(baseline, File.GetAttributes(baseline) | FileAttributes.ReadOnly);
                        try
                        {
                            ProcessResult result = await fileKit.AgniAsync(rowToken, "contracts", "contracts-shop.agni", "--approve", "--json").ConfigureAwait(false);
                            Check.Equal(2, result.ExitCode, "read-only baseline exit code");
                            using JsonDocument json = JsonDocument.Parse(result.Output);
                            Check.Equal("not-written", json.RootElement.GetProperty("status").GetString(), "read-only baseline status");
                            Check.Equal("AGNI3680", json.RootElement.GetProperty("code").GetString(), "read-only baseline code");
                            byte[] after = await File.ReadAllBytesAsync(baseline, rowToken).ConfigureAwait(false);
                            Check.True(approved.AsSpan().SequenceEqual(after), "the read-only baseline is unchanged");
                        }
                        finally
                        {
                            File.SetAttributes(baseline, File.GetAttributes(baseline) & ~FileAttributes.ReadOnly);
                        }
                    }

                    if (OperatingSystem.IsWindows())
                    {
                        return;
                    }

                    using CliKit kit = CliKit.Open("f17-read-only-approval");
                    await CopySampleAsync(kit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                    UnixFileMode mode = File.GetUnixFileMode(kit.Folder);
                    try
                    {
                        File.SetUnixFileMode(kit.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                        ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "contracts-shop.agni", "--approve", "--json").ConfigureAwait(false);
                        Check.Equal(2, result.ExitCode, "write failure exit code");
                        using JsonDocument json = JsonDocument.Parse(result.Output);
                        Check.Equal("not-written", json.RootElement.GetProperty("status").GetString(), "status");
                        Check.Equal("AGNI3680", json.RootElement.GetProperty("code").GetString(), "code");
                        Check.True(!File.Exists(Path.Combine(kit.Folder, "contracts-shop.baseline.json")), "no baseline was written");
                    }
                    finally
                    {
                        File.SetUnixFileMode(kit.Folder, mode);
                    }
                }),
            ], cancellationToken);

    private static async Task Commands_apply_the_approval_lock(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("check and reapproval", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-flow");
                string text = await CopySampleAsync(kit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                await ApproveAsync(kit, "contracts-shop", rowToken).ConfigureAwait(false);
                ProcessResult approved = await kit.AgniAsync(rowToken, "check", "contracts-shop.agni").ConfigureAwait(false);
                Check.Equal(0, approved.ExitCode, "the approved file passes");

                await kit.WriteAsync("contracts-shop.agni", text.Replace("ensures result == (age >= 18)", "ensures result == (age > 18)", StringComparison.Ordinal), rowToken)
                    .ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(rowToken, "check", "contracts-shop.agni").ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, "refused");
                Check.Contains("contracts-shop.agni:28:5: error AGNI3040: This promise of is_adult changed since a person approved it: it was 'ensures result == (age >= 18)' and is now 'ensures result == (age > 18)'.", refused.Error);
                Check.Contains("contracts-shop.agni: 1 error.", refused.Error);

                await ApproveAsync(kit, "contracts-shop", rowToken).ConfigureAwait(false);
                ProcessResult again = await kit.AgniAsync(rowToken, "check", "contracts-shop.agni").ConfigureAwait(false);
                Check.Equal(0, again.ExitCode, "passes once the new sheet is saved as the baseline");
            }),
            ("build with a new binding", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-build");
                string text = await CopySampleAsync(kit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                await ApproveAsync(kit, "contracts-shop", rowToken).ConfigureAwait(false);
                await kit.WriteAsync("contracts-shop.agni", Maths + text, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "build", "contracts-shop.agni").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "refused");
                Check.Contains("error AGNI3044: The .NET binding System.Math.Max (fn Max(a: Int, b: Int) -> Int) is not approved yet.", result.Error);
                Check.True(!result.Error.Contains("AGNI3045", StringComparison.Ordinal), "the raised count is only a follow-on of the binding");
                Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
            }),
            ("run with a changed promise", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-run");
                string text = await CopySampleAsync(kit, "contracts-shop.agni", rowToken).ConfigureAwait(false);
                await ApproveAsync(kit, "contracts-shop", rowToken).ConfigureAwait(false);
                await kit.WriteAsync("contracts-shop.agni", text.Replace("    requires people > 0\n", "    requires people > 1\n", StringComparison.Ordinal), rowToken)
                    .ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "run", "contracts-shop.agni", "--json").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, "refused");
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                Check.Equal("not-built", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal("AGNI3040", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "code");
                Check.Equal(string.Empty, doc.RootElement.TryGetProperty("output", out JsonElement output) ? output.GetString() : string.Empty, "nothing ran");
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

    private static async Task Source_symlink_uses_target_baseline(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using CliKit kit = CliKit.Open("f17-lock-link");
        const string source = "contracts-shop.agni";
        string text = await CopySampleAsync(kit, source, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        File.CreateSymbolicLink(Path.Combine(kit.Folder, "alias.agni"), source);
        await kit.WriteAsync(source, text.Replace("    requires people > 0\n", "", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "alias.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Error);
        Check.Contains("AGNI3042", result.Error);
    }

    private static async Task Promise_key_and_text_must_agree(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-key-text");
        const string source = "contracts-shop.agni";
        await CopySampleAsync(kit, source, cancellationToken).ConfigureAwait(false);
        string saved = await ApproveAsync(kit, "contracts-shop", cancellationToken).ConfigureAwait(false);
        JsonNode baseline = JsonNode.Parse(saved)!;
        JsonNode promise = baseline["functions"]!.AsArray()
            .Single(f => f!["name"]!.GetValue<string>() == "is_adult")!["promises"]![0]!;
        promise["text"] = "ensures true";
        await kit.WriteAsync("contracts-shop.baseline.json", baseline.ToJsonString(), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", source).ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Error);
        Check.Contains("AGNI3046", result.Error);
        Check.Contains("is_adult", result.Error);
    }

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
            Check.Contains("contracts-trust.agni: error AGNI3046: The baseline contracts-trust.baseline.json cannot be used: it is not valid JSON", result.Error);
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
