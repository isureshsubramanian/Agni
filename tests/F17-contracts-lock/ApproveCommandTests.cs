using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class ApproveCommandTests
{
    [Test(Smoke = true)]
    private static Task Approval_command_creates_and_updates_baselines(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("new baseline", Approve_creates_a_baseline_and_locks_new_bindings),
                ("change report", Approve_reports_changes_in_text_and_JSON),
            ], cancellationToken);

    private static async Task Approve_creates_a_baseline_and_locks_new_bindings(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("first approval", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-first");
                await kit.WriteAsync("a.agni", Maths + Clamp, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Contains("Approved. Wrote the first baseline ", result.Output);
                Check.Contains("a.baseline.json\n", result.Output);
                Check.Contains("  added promise of clamp: requires low <= high\n", result.Output);
                Check.Contains("  added promise of clamp: ensures result >= low and result <= high\n", result.Output);
                Check.Contains("  added .NET binding System.Math.Max: fn Max(a: Int, b: Int) -> Int\n", result.Output);
                Check.Contains("  assumption count: 0 before, 1 now\n", result.Output);
                Check.True(result.Output.EndsWith("Taken on trust: 1.\n", StringComparison.Ordinal), "last line: " + result.Output);
                string written = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "a.baseline.json"), rowToken).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(written);
                Check.Equal(1, doc.RootElement.GetProperty("assumptionCount").GetInt32(), "count in the file");
                ProcessResult check = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(0, check.ExitCode, "the approved file passes: " + check.Error);
            }),
            ("approve an assist promise", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-assist");
                await kit.WriteAsync("a.agni", "fn one() -> Int\n    ensures result == 1\n{\n    return 1\n}\n", rowToken).ConfigureAwait(false);
                await kit.WriteAsync("a.baseline.json", """
                    {"sheetVersion":1,"functions":[],"foreign":[],"assumptionCount":0,
                     "assistReview":[{"declaration":"one","promise":"ensures result == 1"}]}
                    """, rowToken).ConfigureAwait(false);
                ProcessResult before = await kit.AgniAsync(rowToken, "audit", "a.agni", "--json").ConfigureAwait(false);
                Check.Equal(1, before.ExitCode, before.Error);
                Check.Contains("added by assist, waiting for review", before.Output);
                ProcessResult locked = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(1, locked.ExitCode, "the promise waits for approval");
                Check.Contains("AGNI3041", locked.Error);
                ProcessResult approved = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, approved.ExitCode, approved.Error);
                Check.Contains("added promise of one: ensures result == 1", approved.Output);
                ProcessResult after = await kit.AgniAsync(rowToken, "audit", "a.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, after.ExitCode, after.Error);
                Check.DoesNotContain("assistReview", after.Output);
                Check.Equal(0, (await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false)).ExitCode, "approved file passes the lock");
            }),
            ("unapproved binding", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-d193");
                await kit.WriteAsync("a.agni", Clamp, rowToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false)).ExitCode, "approve");
                await kit.WriteAsync("a.agni", Maths + Clamp, rowToken).ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, "refused");
                Check.Contains("AGNI3044", refused.Error);
                Check.True(!refused.Error.Contains("AGNI3045", StringComparison.Ordinal), "no follow-on count error");
            }),
            ("refused approval leaves finding acknowledgements unwritten", static async rowToken =>
            {
                const string Id = "half-case-gap-1234";
                using CliKit kit = CliKit.Open("f17-refused-approval");
                await kit.WriteAsync("a.agni", Halving, rowToken).ConfigureAwait(false);
                ContractSheet sheet = CheckedSheet(Halving, "a.agni");
                var record = new QualityRecord(QualityRecord.Fingerprint(sheet.Functions.Single()), false, null,
                    new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [Id] = [] });
                JsonNode baseline = JsonNode.Parse(BaselineJson(sheet))!;
                baseline["important"] = new JsonArray("half");
                baseline["quality"] = new JsonObject { ["half"] = JsonSerializer.SerializeToNode(record, QualityRecord.JsonOptions) };
                string path = await kit.WriteAsync("a.baseline.json", baseline.ToJsonString(), rowToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false);

                ProcessResult refused = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve", "--by", "Asha", "--seen", Id).ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
                Check.Contains("AGNI3440", refused.Error);
                Check.SameItems(before, await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false), "baseline bytes");
            }),
            ("damaged baseline preserves the review metadata on disk", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-damaged-baseline");
                await kit.WriteAsync("a.agni", Halving, rowToken).ConfigureAwait(false);
                string path = await kit.WriteAsync("a.baseline.json", """
                    {"sheetVersion":1,"functions":[],"foreign":[],"assumptionCount":1,"important":["half"],
                     "reReview":[{"function":"half","promise":"ensures result * 2 <= n","stop":"review required"}]}
                    """, rowToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false);

                ProcessResult refused = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
                Check.Contains("AGNI3046: The baseline a.baseline.json cannot be used:", refused.Error);
                Check.Contains("Nothing is approved until a person restores it.", refused.Error);
                Check.SameItems(before, await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false), "baseline bytes");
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

    private static async Task Approve_reports_changes_in_text_and_JSON(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("text changes", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-changes");
                await kit.WriteAsync("a.agni", Maths + Clamp + "\n" + Halving, rowToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false)).ExitCode, "first approval");
                string next = Clamp.Replace("ensures result >= low and result <= high", "ensures result >= low", StringComparison.Ordinal)
                    + "\nfn twice(n: Int) -> Int\n    requires n >= 0 and n < 1000\n{\n    return n * 2\n}\n";
                await kit.WriteAsync("a.agni", next, rowToken).ConfigureAwait(false);
                ProcessResult refused = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(1, refused.ExitCode, "refused before approval");
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                Check.Contains("Approved. Wrote the baseline ", result.Output);
                Check.Contains("  changed promise of clamp: was 'ensures result >= low and result <= high', now 'ensures result >= low'\n", result.Output);
                Check.Contains("  removed promise of half (the function is gone): requires n >= 0\n", result.Output);
                Check.Contains("  added promise of twice: requires n >= 0 and n < 1000\n", result.Output);
                Check.Contains("  removed .NET binding: foreign \"System.Math\" fn Max(a: Int, b: Int) -> Int\n", result.Output);
                Check.Contains("  assumption count: 1 before, 0 now\n", result.Output);
                ProcessResult same = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, same.ExitCode, "approving again");
                Check.Contains("Nothing changed since the old baseline.\n", same.Output);
                ProcessResult check = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(0, check.ExitCode, "passes after approval: " + check.Error);
            }),
            ("options that cannot be used together", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-mixed");
                await kit.WriteAsync("a.agni", Clamp, rowToken).ConfigureAwait(false);
                (string[] Options, string Message)[] mixed =
                [
                    (["--approve", "--by", "Ann", "--examples"], "--approve and --examples cannot be used together. Run them one at a time"),
                    (["--approve", "--answer", "clamp-1-aaaa=yes"], "--approve and --answer cannot be used together."),
                    (["--clear", "clamp", "--examples"], "--clear and --examples cannot be used together."),
                    (["--examples", "--answer", "id=yes"], "--examples and --answer cannot be used together. Run them one at a time."),
                    (["--answer", "id=no", "--examples"], "--examples and --answer cannot be used together. Run them one at a time."),
                    (["--approve", "--clear", "clamp"], "Clearing and approving are separate. Use --clear without --approve."),
                    (["--by", "Ann", "--examples"], "--by needs --approve"),
                    (["--by", "Ann"], "--by needs --approve"),
                ];
                foreach ((string[] options, string message) in mixed)
                {
                    ProcessResult refused = await kit.AgniAsync(rowToken, ["contracts", "a.agni", .. options]).ConfigureAwait(false);
                    Check.Equal(2, refused.ExitCode, string.Join(' ', options));
                    Check.Contains(message, refused.Error);
                    Check.Equal(Clamp, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "a.agni"), rowToken).ConfigureAwait(false), "source unchanged");
                    Check.True(!File.Exists(Path.Combine(kit.Folder, "a.baseline.json")), "nothing approved");
                }
            }),
            ("JSON changes and invalid source", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-approve-json");
                await kit.WriteAsync("a.agni", Clamp, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve", "--json").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
                using JsonDocument doc = JsonDocument.Parse(result.Output);
                Check.Equal("approved", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(2, doc.RootElement.GetProperty("changes").GetArrayLength(), "two added promises");
                Check.Equal(0, doc.RootElement.GetProperty("assumptionCount").GetInt32(), "count");
                await kit.WriteAsync("bad.agni", "fn f(x: Int) -> Int {\n    return y\n}\n", rowToken).ConfigureAwait(false);
                ProcessResult bad = await kit.AgniAsync(rowToken, "contracts", "bad.agni", "--approve").ConfigureAwait(false);
                Check.Equal(1, bad.ExitCode, "refused");
                Check.True(!File.Exists(Path.Combine(kit.Folder, "bad.baseline.json")), "no baseline for a file with mistakes");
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

}
