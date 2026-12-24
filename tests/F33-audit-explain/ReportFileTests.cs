using System.Text.Json;
using Agni.Diagnostics;
using Agni.TestRunner;
using Agni.Tests.Tooling;

namespace Agni.Tests.AuditExplain;

internal static class ReportFileTests
{
    private const string BadCheckSource =
        "fn wrong() -> Int {\n"
        + "    let x: Int = \"three\"\n"
        + "    return 1;\n"
        + "}\n";

    private const string CleanSource =
        "fn double(n: Int) -> Int\n"
        + "    requires n >= 0 and n <= 1000\n"
        + "    ensures result == n * 2\n"
        + "{\n"
        + "    return n * 2\n"
        + "}\n\n"
        + "fn main() {\n"
        + "    print(\"{double(4)}\")\n"
        + "}\n";

    private const string VerifySource =
        "fn add_fee(amount: Int) -> Int\n"
        + "    requires amount >= 0 and amount <= 1_000_000\n"
        + "    ensures result > amount\n"
        + "{\n"
        + "    return amount + 25\n"
        + "}\n\n"
        + "fn less(amount: Int) -> Int\n"
        + "    ensures result > amount\n"
        + "{\n"
        + "    return amount - 1\n"
        + "}\n\n"
        + "lemma unfinished(n: Int)\n"
        + "    requires n >= 0\n"
        + "    ensures n + 0 == n\n"
        + "{\n"
        + "    ??\n"
        + "}\n\n"
        + "fn main() {\n"
        + "    print(\"{add_fee(5)}\")\n"
        + "}\n";

    private const string AuditBankSource =
        "fn withdraw(balance: Int, amount: Int) -> Int\n"
        + "    requires amount > 0\n"
        + "    ensures result >= 0\n"
        + "{\n"
        + "    return balance - amount\n"
        + "}\n\n"
        + "fn main() {\n"
        + "    print(\"{withdraw(5, 9)}\")\n"
        + "}\n";

    [Test(Smoke = true)]
    private static Task Report_file_from_check_verify_and_audit_has_valid_shape_codes_and_positions(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("write failures", Output_write_failures_use_the_file_error),
                ("check report shape codes and positions", Check_writes_sarif_report_with_codes_and_positions),
                ("verify report shape codes and positions", Verify_writes_sarif_report_for_broken_and_unproved_items),
                ("audit report shape codes and positions", Audit_writes_sarif_report_for_re_review_flags_and_broken_baseline),
                ("report option usage and json combination", Report_option_handles_nested_paths_json_and_usage_errors),
                ("protected output paths", Output_leaves_program_inputs_unchanged),
            ],
            cancellationToken);

    private static async Task Check_writes_sarif_report_with_codes_and_positions(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-report-check");
        await kit.WriteAsync("bad.agni", BadCheckSource, cancellationToken).ConfigureAwait(false);
        ProcessResult failed = await kit.AgniAsync(cancellationToken, "check", "bad.agni", "--report", "check.sarif").ConfigureAwait(false);
        Check.Equal(1, failed.ExitCode, "check exit code: " + failed.Error);

        string reportPath = Path.Combine(kit.Folder, "check.sarif");
        byte[] raw = await File.ReadAllBytesAsync(reportPath, cancellationToken).ConfigureAwait(false);
        AssertPlainUtf8(raw);

        using (JsonDocument doc = JsonDocument.Parse(raw))
        {
            JsonElement run = AssertSarifEnvelope(doc.RootElement);
            HashSet<string> ruleIds = ReadRuleIds(run);
            Check.True(ruleIds.Contains("AGNI1002"), "semicolon rule in driver.rules");
            Check.True(ruleIds.Contains("AGNI2005"), "type mismatch rule in driver.rules");

            JsonElement[] results = [.. run.GetProperty("results").EnumerateArray()];
            Check.True(results.Length >= 2, "both diagnostics are written");
            AssertAllResultsMatchRules(results, ruleIds);

            JsonElement mismatch = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI2005");
            Check.Equal("error", mismatch.GetProperty("level").GetString(), "AGNI2005 level");
            AssertLocation(mismatch, "bad.agni", 2, 18);

            JsonElement semicolon = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI1002");
            Check.Equal("error", semicolon.GetProperty("level").GetString(), "AGNI1002 level");
            AssertLocation(semicolon, "bad.agni", 3, 13);
        }

        await kit.WriteAsync("clean.agni", CleanSource, cancellationToken).ConfigureAwait(false);
        ProcessResult clean = await kit.AgniAsync(cancellationToken, "check", "clean.agni", "--report", "clean.sarif").ConfigureAwait(false);
        Check.Equal(0, clean.ExitCode, "clean check exit code: " + clean.Error);
        using JsonDocument cleanDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "clean.sarif"), cancellationToken).ConfigureAwait(false));
        JsonElement cleanRun = AssertSarifEnvelope(cleanDoc.RootElement);
        Check.Equal(0, cleanRun.GetProperty("results").GetArrayLength(), "clean file produces zero SARIF results");
    }

    private static async Task Verify_writes_sarif_report_for_broken_and_unproved_items(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-report-verify");
        await kit.WriteAsync("shop.agni", VerifySource, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "shop.agni", "--report", "verify.sarif").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "verify exit code: " + result.Error);

        using (JsonDocument doc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "verify.sarif"), cancellationToken).ConfigureAwait(false)))
        {
            JsonElement run = AssertSarifEnvelope(doc.RootElement);
            HashSet<string> ruleIds = ReadRuleIds(run);
            JsonElement[] results = [.. run.GetProperty("results").EnumerateArray()];
            AssertAllResultsMatchRules(results, ruleIds);
            Check.True(results.All(static r => !r.GetProperty("message").GetProperty("text").GetString()!.StartsWith("add_fee:", StringComparison.Ordinal)), "proved obligations in add_fee are omitted");

            JsonElement brokenPromise = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3120");
            Check.Equal("error", brokenPromise.GetProperty("level").GetString(), "broken promise level");
            Check.Contains("ensures result > amount", brokenPromise.GetProperty("message").GetProperty("text").GetString()!);
            AssertLocation(brokenPromise, "shop.agni", 9, 5);

            JsonElement brokenOverflow = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3124");
            Check.Equal("error", brokenOverflow.GetProperty("level").GetString(), "broken arithmetic level");
            AssertLocation(brokenOverflow, "shop.agni", 11, 19);

            JsonElement hole = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3184");
            Check.Equal("warning", hole.GetProperty("level").GetString(), "proof hole level");
            AssertLocation(hole, "shop.agni", 18, 5);
        }

        await kit.WriteAsync("clean.agni", CleanSource, cancellationToken).ConfigureAwait(false);
        ProcessResult proved = await kit.AgniAsync(cancellationToken, "verify", "clean.agni", "--report", "proved.sarif").ConfigureAwait(false);
        Check.Equal(0, proved.ExitCode, "all-proved verify exit code: " + proved.Error);
        using JsonDocument provedDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "proved.sarif"), cancellationToken).ConfigureAwait(false));
        JsonElement provedRun = AssertSarifEnvelope(provedDoc.RootElement);
        Check.Equal(0, provedRun.GetProperty("results").GetArrayLength(), "all-proved file produces zero SARIF results");
    }

    private static async Task Audit_writes_sarif_report_for_re_review_flags_and_broken_baseline(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-report-audit");
        await kit.WriteAsync("bank.agni", AuditBankSource, cancellationToken).ConfigureAwait(false);

        ProcessResult noBaseline = await kit.AgniAsync(cancellationToken, "audit", "bank.agni", "--report", "none.sarif").ConfigureAwait(false);
        Check.Equal(0, noBaseline.ExitCode, "audit without baseline");
        using (JsonDocument noneDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "none.sarif"), cancellationToken).ConfigureAwait(false)))
        {
            Check.Equal(0, AssertSarifEnvelope(noneDoc.RootElement).GetProperty("results").GetArrayLength(), "no baseline has empty results");
        }

        ProcessResult approve = await kit.AgniAsync(cancellationToken, "contracts", "bank.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approve.ExitCode, "approve bank: " + approve.Error);
        ProcessResult runProgram = await kit.AgniAsync(cancellationToken, "run", "bank.agni").ConfigureAwait(false);
        Check.Equal(70, runProgram.ExitCode, "program stops on broken ensures");

        ProcessResult flagged = await kit.AgniAsync(cancellationToken, "audit", "bank.agni", "--report", "flagged.sarif").ConfigureAwait(false);
        Check.Equal(1, flagged.ExitCode, "audit exits 1 when flag waits");
        using (JsonDocument flaggedDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "flagged.sarif"), cancellationToken).ConfigureAwait(false)))
        {
            JsonElement run = AssertSarifEnvelope(flaggedDoc.RootElement);
            HashSet<string> ruleIds = ReadRuleIds(run);
            JsonElement[] results = [.. run.GetProperty("results").EnumerateArray()];
            Check.Equal(1, results.Length, "one waiting re-review flag");
            AssertAllResultsMatchRules(results, ruleIds);
            Check.Equal("AGNI3103", results[0].GetProperty("ruleId").GetString(), "re-review flag code");
            Check.Equal("error", results[0].GetProperty("level").GetString(), "re-review flag level");
            Check.Contains("withdraw: ensures result >= 0", results[0].GetProperty("message").GetProperty("text").GetString()!);
            AssertLocation(results[0], "bank.agni", 3, 5);
        }

        await kit.WriteAsync("bank.baseline.json", "{ \"reReview\": 9 }", cancellationToken).ConfigureAwait(false);
        ProcessResult broken = await kit.AgniAsync(cancellationToken, "audit", "bank.agni", "--report", "broken.sarif").ConfigureAwait(false);
        Check.Equal(1, broken.ExitCode, "broken baseline exits 1");
        using JsonDocument brokenDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "broken.sarif"), cancellationToken).ConfigureAwait(false));
        JsonElement brokenResult = AssertSarifEnvelope(brokenDoc.RootElement).GetProperty("results")[0];
        Check.Equal("AGNI3046", brokenResult.GetProperty("ruleId").GetString(), "unreadable baseline code");
        AssertLocation(brokenResult, "bank.agni", 1, 1);
    }

    private static async Task Report_option_handles_nested_paths_json_and_usage_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-report-options");
        await kit.WriteAsync("bad.agni", BadCheckSource, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("clean.agni", CleanSource, cancellationToken).ConfigureAwait(false);

        ProcessResult combined = await kit.AgniAsync(cancellationToken, "check", "bad.agni", "--json", "--report", "reports/out.sarif").ConfigureAwait(false);
        Check.Equal(1, combined.ExitCode, "combined json and report exit code");
        using (JsonDocument stdoutDoc = JsonDocument.Parse(combined.Output))
        {
            Check.Equal("check", stdoutDoc.RootElement.GetProperty("command").GetString(), "stdout remains command json");
        }

        using (JsonDocument fileDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "reports", "out.sarif"), cancellationToken).ConfigureAwait(false)))
        {
            JsonElement run = AssertSarifEnvelope(fileDoc.RootElement);
            Check.True(run.GetProperty("results").GetArrayLength() >= 2, "nested report written");
        }

        ProcessResult missingValue = await kit.AgniAsync(cancellationToken, "check", "clean.agni", "--report").ConfigureAwait(false);
        Check.Equal(2, missingValue.ExitCode, "missing report file path is a usage error");

        ProcessResult folderTarget = await kit.AgniAsync(cancellationToken, "check", "clean.agni", "--report", "reports").ConfigureAwait(false);
        Check.Equal(2, folderTarget.ExitCode, "directory as report file is a usage error");

        ProcessResult unsupported = await kit.AgniAsync(cancellationToken, "run", "clean.agni", "--report", "run.sarif").ConfigureAwait(false);
        Check.Equal(2, unsupported.ExitCode, "run does not accept --report");
    }

    private static async Task Output_leaves_program_inputs_unchanged(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-protected-output");
        const string Entry = "use helper\n\nfn main() {}\n";
        const string Helper = "fn utility() {}\n";
        string entry = await kit.WriteAsync("main.agni", Entry, cancellationToken).ConfigureAwait(false);
        string helper = await kit.WriteAsync("helper.agni", Helper, cancellationToken).ConfigureAwait(false);
        foreach ((string command, string input, string option, string target) in new[]
        {
            ("check", "main.agni", "--report", "./main.agni"),
            ("check", "helper.agni", "--report", "./main.agni"),
            ("doc", "helper.agni", "--out", "./main.agni"),
            ("check", "helper.agni", "--report", "fresh.AGNI"),
            ("doc", "helper.agni", "--out", "build.AgNiPrOj"),
            ("check", "helper.agni", "--report", "AGNI.TOML"),
            ("check", "helper.agni", "--report", "FRESH.BASELINE.JSON"),
            ("check", "helper.agni", "--report", "AGNI.LOCK"),
            ("verify", "main.agni", "--report", helper),
            ("audit", "main.agni", "--report", "main.baseline.json"),
            ("spec", "main.agni", "--report", "agni.lock"),
            ("doc", "main.agni", "--out", helper),
        })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command, input, option, target).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, command + " must refuse " + target);
            Check.Contains("Choose a different output file", result.Error);
            Check.Equal(Entry, await File.ReadAllTextAsync(entry, cancellationToken).ConfigureAwait(false), "entry is unchanged");
            Check.Equal(Helper, await File.ReadAllTextAsync(helper, cancellationToken).ConfigureAwait(false), "dependency is unchanged");
            Check.True(!File.Exists(Path.Combine(kit.Folder, "main.baseline.json")), "baseline was not created");
            Check.True(!File.Exists(Path.Combine(kit.Folder, "agni.lock")), "lock was not created");
        }
    }

    private static async Task Output_write_failures_use_the_file_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-write-failure");
        await kit.WriteAsync("main.agni", CleanSource, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("blocked", "keep", cancellationToken).ConfigureAwait(false);
        foreach (string command in new[] { "check", "verify", "audit", "spec", "doc" })
        {
            bool docs = command == "doc";
            string[] args = docs ? [command, "main.agni", "--out", "blocked/out"]
                : [command, "main.agni", "--report", "blocked/out", "--json"];
            ProcessResult result = await kit.AgniAsync(cancellationToken, args).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, command + " write failure");
            if (docs)
            {
                Check.Contains("AGNI3680", result.Error);
            }
            else
            {
                using JsonDocument json = JsonDocument.Parse(result.Output);
                Check.Equal("not-written", json.RootElement.GetProperty("status").GetString(), command + " write status");
                Check.Equal("AGNI3680", json.RootElement.GetProperty("code").GetString(), command + " write code");
            }
        }
    }

    internal static void AssertPlainUtf8(byte[] bytes)
    {
        Check.True(bytes.Length > 0 && bytes[^1] == (byte)'\n', "ends with newline");
        Check.True(bytes.Length < 3 || bytes[0] != 0xEF || bytes[1] != 0xBB || bytes[2] != 0xBF, "no UTF-8 BOM");
        Check.True(Array.IndexOf(bytes, (byte)'\r') < 0, "LF line endings only");
    }

    internal static JsonElement AssertSarifEnvelope(JsonElement root)
    {
        Check.Equal("2.1.0", root.GetProperty("version").GetString(), "SARIF version");
        Check.Equal(SarifReport.SchemaUri, root.GetProperty("$schema").GetString(), "SARIF schema");
        JsonElement runs = root.GetProperty("runs");
        Check.Equal(1, runs.GetArrayLength(), "exactly one run");
        JsonElement run = runs[0];
        JsonElement driver = run.GetProperty("tool").GetProperty("driver");
        Check.Equal("agni", driver.GetProperty("name").GetString(), "tool.driver.name");
        return run;
    }

    internal static HashSet<string> ReadRuleIds(JsonElement run)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement rule in run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray())
        {
            string? id = rule.GetProperty("id").GetString();
            Check.True(DiagnosticCodes.IsWellFormed(id), $"rule id '{id}' is a well-formed AGNI code");
            Check.True(ids.Add(id!), $"rule id '{id}' is listed once");
        }

        return ids;
    }

    internal static void AssertAllResultsMatchRules(IEnumerable<JsonElement> results, HashSet<string> ruleIds)
    {
        foreach (JsonElement result in results)
        {
            string? ruleId = result.GetProperty("ruleId").GetString();
            Check.True(DiagnosticCodes.IsWellFormed(ruleId), $"result ruleId '{ruleId}' is an AGNI code");
            Check.True(ruleIds.Contains(ruleId!), $"result ruleId '{ruleId}' is declared in driver.rules");
            string? level = result.GetProperty("level").GetString();
            Check.True(level is "error" or "warning" or "note", $"valid SARIF level '{level}'");
            string? text = result.GetProperty("message").GetProperty("text").GetString();
            Check.True(!string.IsNullOrWhiteSpace(text), "non-empty message.text");
        }
    }

    internal static void AssertLocation(JsonElement result, string expectedUri, int expectedLine, int expectedColumn)
    {
        JsonElement locations = result.GetProperty("locations");
        Check.Equal(1, locations.GetArrayLength(), "one physicalLocation");
        JsonElement physical = locations[0].GetProperty("physicalLocation");
        Check.Equal(expectedUri, physical.GetProperty("artifactLocation").GetProperty("uri").GetString(), "artifactLocation.uri");
        JsonElement region = physical.GetProperty("region");
        Check.Equal(expectedLine, region.GetProperty("startLine").GetInt32(), "region.startLine");
        Check.Equal(expectedColumn, region.GetProperty("startColumn").GetInt32(), "region.startColumn");
    }
}
