using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.AuditExplain;
using Agni.Tests.Tooling;

namespace Agni.Tests.SpecQuality;

internal static class SpecReportTests
{
    private static readonly string WeakSpecSource =
        new string('/', 2) + " Impossible input contract.\n"
        + "pub fn impossible(x: Int) -> Int\n"
        + "    requires x > 10\n"
        + "    requires x < 5\n"
        + "    ensures result == x\n"
        + "{\n"
        + "    return x\n"
        + "}\n\n"
        + new string('/', 2) + " Leaves the result unrestricted.\n"
        + "pub fn empty_promise(x: Int) -> Int\n"
        + "    requires x >= 0\n"
        + "    ensures x >= 0\n"
        + "{\n"
        + "    return x\n"
        + "}\n\n"
        + new string('/', 2) + " Generic function is skipped with reason.\n"
        + "pub fn keep<T>(x: T) -> T\n"
        + "    requires true\n"
        + "{\n"
        + "    return x\n"
        + "}\n\n"
        + new string('/', 2) + " Exact specification.\n"
        + "pub fn step(x: Int) -> Int\n"
        + "    requires x >= 0 and x <= 100\n"
        + "    ensures result == x + 1\n"
        + "{\n"
        + "    return x + 1\n"
        + "}\n";

    private static readonly string StrongSpecSource =
        new string('/', 2) + " Exact specification.\n"
        + "pub fn step(x: Int) -> Int\n"
        + "    requires x >= 0 and x <= 100\n"
        + "    ensures result == x + 1\n"
        + "{\n"
        + "    return x + 1\n"
        + "}\n";

    [Test(Smoke = true)]
    private static async Task Report_file_written_by_agni_spec(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f32-spec-report");
        await kit.WriteAsync("weak.agni", WeakSpecSource, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "spec", "weak.agni", "--report", "spec.sarif").ConfigureAwait(false);
        Check.Equal(1, run.ExitCode, "unmarked spec findings exit 1: " + run.Error);

        byte[] raw = await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "spec.sarif"), cancellationToken).ConfigureAwait(false);
        ReportFileTests.AssertPlainUtf8(raw);
        using (JsonDocument doc = JsonDocument.Parse(raw))
        {
            JsonElement sarifRun = ReportFileTests.AssertSarifEnvelope(doc.RootElement);
            HashSet<string> ruleIds = ReportFileTests.ReadRuleIds(sarifRun);
            JsonElement[] results = [.. sarifRun.GetProperty("results").EnumerateArray()];
            ReportFileTests.AssertAllResultsMatchRules(results, ruleIds);

            JsonElement impossible = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3442");
            Check.Equal("error", impossible.GetProperty("level").GetString(), "impossible requires level");
            ReportFileTests.AssertLocation(impossible, "weak.agni", 3, 5);

            JsonElement saysNothing = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3443");
            Check.Equal("warning", saysNothing.GetProperty("level").GetString(), "says-nothing level");
            ReportFileTests.AssertLocation(saysNothing, "weak.agni", 13, 5);

            JsonElement notChecked = results.First(static r => r.GetProperty("ruleId").GetString() == "AGNI3449");
            Check.Equal("note", notChecked.GetProperty("level").GetString(), "not-checked level");
            ReportFileTests.AssertLocation(notChecked, "weak.agni", 19, 8);

            Check.True(results.All(static r => !r.GetProperty("message").GetProperty("text").GetString()!.StartsWith("step:", StringComparison.Ordinal)), "strong function produces no finding");
        }

        await kit.WriteAsync("strong.agni", StrongSpecSource, cancellationToken).ConfigureAwait(false);
        ProcessResult clean = await kit.AgniAsync(cancellationToken, "spec", "strong.agni", "--report", "strong.sarif").ConfigureAwait(false);
        Check.Equal(0, clean.ExitCode, "strong spec exits 0: " + clean.Error);
        using (JsonDocument cleanDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(kit.Folder, "strong.sarif"), cancellationToken).ConfigureAwait(false)))
        {
            Check.Equal(0, ReportFileTests.AssertSarifEnvelope(cleanDoc.RootElement).GetProperty("results").GetArrayLength(), "no findings in SARIF");
        }

        SyntaxTree tree = Parser.Parse(new SourceFile("strong.agni", StrongSpecSource));
        SpecFinding[] catalogue =
        [
            new("step-1", "step", "impossible-requires", "impossible", "check lines", []),
            new("step-2", "step", "says-nothing", "empty", "add ensures", []),
            new("step-3", "step", "wrong-version", "wrong version", "strengthen ensures", [("x", "0")]),
            new("step-4", "step", "case-gap", "case gap", "cover zero", []),
            new("step-5", "step", "field-gap", "field gap", "cover field", []),
            new("step-6", "step", "read-back", "read-back mismatch", "reword", []),
            new("step-7", "step", "second-opinion", "disagreement", "review", []),
            new("step-8", "step", "not-checked", "skipped", null, []),
        ];
        using JsonDocument allKindsDoc = JsonDocument.Parse(SarifReport.ToJson(SpecReport.ToSarifEntries(tree, [], catalogue)));
        JsonElement allKindsRun = ReportFileTests.AssertSarifEnvelope(allKindsDoc.RootElement);
        HashSet<string> allRuleIds = ReportFileTests.ReadRuleIds(allKindsRun);
        Check.SameItems(
            ["AGNI3442", "AGNI3443", "AGNI3444", "AGNI3445", "AGNI3446", "AGNI3447", "AGNI3448", "AGNI3449"],
            allRuleIds,
            "every spec finding kind maps to its AGNI3442..AGNI3449 rule id");
    }
}
