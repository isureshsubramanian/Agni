using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Cli;
using Agni.Diagnostics;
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
            ("compare two promises without approving either", static rowToken =>
            {
                rowToken.ThrowIfCancellationRequested();
                const string Initial = "fn total(n: Int) -> Int\n    ensures result >= 0\n{\n    return n\n}\n";
                string changed = Initial.Replace(">= 0", ">= -100", StringComparison.Ordinal);
                var file = new SourceFile("total.agni", changed);
                Baseline baseline = Approved(BaselineJson(CheckedSheet(Initial)));
                ContractSheet sheet = CheckedSheet(changed);
                var diff = BaselineChanges.Review(sheet, baseline);
                Check.Equal(1, diff.Count, "one changed promise");
                Check.SameItems(BaselineChanges.Describe(sheet, baseline), diff.Select(c => c.Description));
                PromisePreview preview = PromisePreview.Create(diff[0], file);
                Check.Equal(2, preview.Position!.Value.Line);
                Check.Equal("ensures result >= 0", preview.Before!.Text);
                Check.Equal("ensures result >= -100", preview.After!.Text);
                Check.SameItems(["IntegerLiteral"], preview.Before.Tokens.Where(t => t.Changed).Select(t => t.Kind));
                Check.SameItems(["Minus", "IntegerLiteral"], preview.After.Tokens.Where(t => t.Changed).Select(t => t.Kind));
                string display = preview.Text("total");
                Check.Contains("- ensures result >= 0", display);
                Check.Contains("+ ensures result >= -100", display);
                Check.Contains("^^^^", display);
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    preview.Write(writer);
                    writer.WriteEndObject();
                }

                using var json = JsonDocument.Parse(buffer.ToArray());
                Check.True(json.RootElement.GetProperty("complete").GetBoolean(), "complete preview");
                JsonElement after = json.RootElement.GetProperty("after");
                Check.Equal(preview.After.Text, after.GetProperty("text").GetString());
                var highlighted = after.GetProperty("tokens").EnumerateArray()
                    .Where(t => t.GetProperty("changed").GetBoolean())
                    .Select(t => preview.After.Text.Substring(t.GetProperty("startUtf16").GetInt32(), t.GetProperty("lengthUtf16").GetInt32()));
                Check.SameItems(["-", "100"], highlighted);
                var tooLong = diff[0] with { Before = diff[0].Before! with { Text = new string('x', 5000) } };
                var incomplete = PromisePreview.Create(tooLong, file);
                Check.True(!incomplete.Complete && incomplete.Text("total").Contains("incomplete", StringComparison.Ordinal),
                    "large comparisons cannot look unchanged");
                Check.True(ApprovalLock.Compare(sheet, baseline, file).Count != 0, "review leaves the approval in force");
                Check.Equal(0, BaselineChanges.Review(CheckedSheet(Initial), baseline).Count, "unchanged");
                var added = PromisePreview.Create(BaselineChanges.Review(sheet, null).First(c => c.After is not null), file);
                Check.True(added.Before is null && added.After!.Tokens.All(t => t.Changed), "new promise");
                var removed = PromisePreview.Create(BaselineChanges.Review(CheckedSheet(Halving), baseline)
                    .Single(c => c.Function == "total"), file);
                Check.True(removed.Before is not null && removed.After is null && removed.Position is null, "removed promise");
                Check.Equal(@"🛒\u{001B}\u{202E}\u{000A}", PromisePreview.Visible("🛒\u001b\u202e\n"));
                return Task.CompletedTask;
            }),
            ("visible callers in a read-only comparison", CallerRows.CompareAsync),
            ("a broken promise has one verdict throughout the preview", static async rowToken =>
            {
                const string Initial = "fn small(b: Byte) -> Int\n    ensures result < 200\n{\n    return 0\n}\n";
                using CliKit kit = CliKit.Open("f17-diff-broken");
                await kit.WriteAsync("a.agni", Initial.Replace("return 0", "return b.to_int()", StringComparison.Ordinal), rowToken).ConfigureAwait(false);
                string saved = BaselineJson(Sheet(Initial, Verdict.Proved));
                string path = await kit.WriteAsync("a.baseline.json", saved, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--diff", "--json").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Error);
                using JsonDocument document = JsonDocument.Parse(result.Output);
                JsonElement comparison = document.RootElement.GetProperty("comparisons").EnumerateArray().Single();
                JsonElement change = comparison.GetProperty("changes").EnumerateArray().Single();
                Check.Equal("Proved", change.GetProperty("before").GetProperty("verdict").GetString());
                Check.Equal("Broken", change.GetProperty("after").GetProperty("verdict").GetString());
                Check.Contains("Proved before, Broken now", change.GetProperty("description").GetString()!);
                Check.Equal(saved, await File.ReadAllTextAsync(path, rowToken).ConfigureAwait(false), "no approval recorded");
            }),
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
            ("a missing, changed or older approval is noticed", static async rowToken =>
            {
                const string Source = "fn one() -> Int\n    ensures result == 1\n{\n    return 1\n}\n\nfn main() {\n    print(\"{one()}\")\n}\n";
                using CliKit kit = CliKit.Open("f17-approval-required");
                await kit.WriteAsync("a.agni", Source, rowToken).ConfigureAwait(false);
                string path = Path.Combine(kit.Folder, "a.baseline.json");
                ProcessResult free = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.True(!free.Error.Contains("AGNI3041", StringComparison.Ordinal), "nothing is asked without the setting: " + free.Error);
                await kit.WriteAsync("agni.toml", "name = \"shop\"\napprovals = \"required\"\n", rowToken).ConfigureAwait(false);
                foreach (string command in new[] { "check", "run" })
                {
                    ProcessResult warned = await kit.AgniAsync(rowToken, command, "a.agni").ConfigureAwait(false);
                    Check.Equal(0, warned.ExitCode, command + " still works: " + warned.Error);
                    Check.Contains("warning AGNI3041", warned.Error);
                }

                ProcessResult approved = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve", "--by", "Asha Rao").ConfigureAwait(false);
                Check.Equal(0, approved.ExitCode, approved.Error);
                Check.Contains("Approved by Asha Rao on ", approved.Output);
                Check.Contains("(name typed, not checked)", approved.Output);
                ProcessResult audit = await kit.AgniAsync(rowToken, "audit", "a.agni").ConfigureAwait(false);
                Check.Equal(0, audit.ExitCode, audit.Output + audit.Error);
                Check.Contains("Approved by Asha Rao on ", audit.Output);
                string good = await File.ReadAllTextAsync(path, rowToken).ConfigureAwait(false);

                await File.WriteAllTextAsync(path, good.ReplaceLineEndings("\r\n"), rowToken).ConfigureAwait(false);
                ProcessResult lines = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(0, lines.ExitCode, "other line endings are no change: " + lines.Error);

                await File.WriteAllTextAsync(path, good.Replace("Asha Rao", "Ben", StringComparison.Ordinal), rowToken).ConfigureAwait(false);
                foreach (string[] arguments in new[] { new[] { "check", "a.agni" }, ["contracts", "a.agni", "--approve"], ["contracts", "a.agni", "--important", "one"] })
                {
                    ProcessResult changed = await kit.AgniAsync(rowToken, arguments).ConfigureAwait(false);
                    Check.Equal(1, changed.ExitCode, "a changed approval is refused by " + string.Join(' ', arguments));
                    Check.Contains("AGNI3046", changed.Error);
                    Check.Contains("changed after Agni wrote it", changed.Error);
                }

                foreach ((string label, string? text) in new[] { ("missing", null), ("older", good.Replace("approvalFingerprint", "olderField", StringComparison.Ordinal)) })
                {
                    File.Delete(path);
                    if (text is not null)
                    {
                        await File.WriteAllTextAsync(path, text, rowToken).ConfigureAwait(false);
                    }

                    foreach (string[] arguments in new[] { new[] { "build", "a.agni", "--msbuild" }, ["audit", "a.agni"] })
                    {
                        ProcessResult stopped = await kit.AgniAsync(rowToken, arguments).ConfigureAwait(false);
                        Check.Equal(1, stopped.ExitCode, label + " approval stops " + arguments[0] + ": " + stopped.Output);
                        Check.Contains("AGNI3041", stopped.Error);
                    }
                }
            }),
            ("a person marks an important function with a command", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f17-important-mark");
                await kit.WriteAsync("a.agni", "fn one() -> Int\n    ensures result == 1\n{\n    return 1\n}\n", rowToken).ConfigureAwait(false);
                ProcessResult early = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--important", "one").ConfigureAwait(false);
                Check.Equal(1, early.ExitCode, "marking needs an approval first");
                ProcessResult approved = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--approve").ConfigureAwait(false);
                Check.Contains("(no name given)", approved.Output);
                ProcessResult marked = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--important", "one").ConfigureAwait(false);
                Check.Equal(0, marked.ExitCode, marked.Error);
                ProcessResult two = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Contains("AGNI3100", two.Error);
                ProcessResult unknown = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--important", "none").ConfigureAwait(false);
                Check.Contains("Unknown function none", unknown.Error);
                ProcessResult plain = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--not-important", "one").ConfigureAwait(false);
                Check.Contains("no longer important", plain.Output);
                ProcessResult clean = await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false);
                Check.Equal(0, clean.ExitCode, "the file is whole after both marks: " + clean.Error);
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
                string[][] previews = [["--diff"], ["--diff", "--json"]];
                foreach (string[] options in previews)
                {
                    ProcessResult preview = await kit.AgniAsync(rowToken, ["contracts", "a.agni", .. options]).ConfigureAwait(false);
                    Check.Equal(1, preview.ExitCode, string.Join(' ', options));
                    Check.Contains("AGNI3046", preview.Output + preview.Error);
                }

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
                ProcessResult first = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--diff", "--json").ConfigureAwait(false);
                Check.Equal(0, first.ExitCode, "diff without a baseline: " + first.Error);
                using JsonDocument firstDoc = JsonDocument.Parse(first.Output);
                JsonElement missing = firstDoc.RootElement.GetProperty("comparisons").EnumerateArray().Single();
                Check.True(!missing.GetProperty("hadBaseline").GetBoolean(), "no baseline yet");
                Check.Equal(2, missing.GetProperty("changes").GetArrayLength(), "two new promises");
                Check.Equal(1, missing.GetProperty("callers").GetArrayLength(), "one caller list per function");
                ProcessResult firstText = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--diff").ConfigureAwait(false);
                Check.Equal(0, firstText.ExitCode, "text diff without a baseline: " + firstText.Error);
                Check.Contains("+ requires low <= high", firstText.Output);
                Check.True(!File.Exists(Path.Combine(kit.Folder, "a.baseline.json")), "diff writes no baseline");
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

                const string Old = "ensures result >= low and result <= high";
                const string New = "ensures result >= low";
                string path = await kit.WriteAsync("a.baseline.json", BaselineJson(CheckedSheet(Clamp, "a.agni")), rowToken).ConfigureAwait(false);
                byte[] before = await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false);
                (string Source, int Changes)[] versions = [(Clamp, 0), (Clamp.Replace(Old, New, StringComparison.Ordinal), 1)];
                foreach ((string source, int changes) in versions)
                {
                    await kit.WriteAsync("a.agni", source, rowToken).ConfigureAwait(false);
                    ProcessResult text = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--diff").ConfigureAwait(false);
                    Check.Equal(0, text.ExitCode, "text diff: " + text.Error);
                    Check.Equal(changes == 1, text.Output.Contains("- " + Old, StringComparison.Ordinal), "old line");
                    Check.Equal(changes == 1, text.Output.Contains("+ " + New, StringComparison.Ordinal), "new line");
                    ProcessResult json = await kit.AgniAsync(rowToken, "contracts", "a.agni", "--diff", "--json").ConfigureAwait(false);
                    Check.Equal(0, json.ExitCode, "JSON diff: " + json.Error);
                    using JsonDocument diff = JsonDocument.Parse(json.Output);
                    Check.Equal("diff", diff.RootElement.GetProperty("status").GetString(), "status");
                    Check.True(diff.RootElement.GetProperty("complete").GetBoolean(), "complete diff");
                    JsonElement comparison = diff.RootElement.GetProperty("comparisons").EnumerateArray().Single();
                    Check.Contains("a.baseline.json", comparison.GetProperty("baseline").GetString()!);
                    Check.True(comparison.GetProperty("hadBaseline").GetBoolean(), "baseline found");
                    Check.Equal(changes, comparison.GetProperty("changes").GetArrayLength(), "changed promises");
                    Check.Equal(changes, comparison.GetProperty("callers").GetArrayLength(), "only changed functions");
                    foreach (JsonElement change in comparison.GetProperty("changes").EnumerateArray())
                    {
                        Check.Equal("clamp", change.GetProperty("function").GetString());
                        Check.Contains(New, change.GetProperty("description").GetString()!);
                        Check.Equal(Old, change.GetProperty("before").GetProperty("text").GetString());
                        Check.Equal(New, change.GetProperty("after").GetProperty("text").GetString());
                        foreach (string side in (string[])["before", "after"])
                        {
                            Check.True(!string.IsNullOrEmpty(change.GetProperty(side).GetProperty("verdict").GetString()), side + " verdict");
                            Check.True(change.GetProperty(side).GetProperty("tokens").GetArrayLength() > 0, side + " tokens");
                        }
                    }

                    string[][] mixed = [["--approve", "--diff"], ["--clear", "clamp", "--diff"]];
                    foreach (string[] options in mixed)
                    {
                        ProcessResult refused = await kit.AgniAsync(rowToken, ["contracts", "a.agni", .. options]).ConfigureAwait(false);
                        Check.True(refused.ExitCode != 0, string.Join(' ', options));
                        Check.Contains("--diff", refused.Error);
                    }

                    Check.SameItems(before, await File.ReadAllBytesAsync(path, rowToken).ConfigureAwait(false), "baseline bytes");
                    Check.Equal(source, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "a.agni"), rowToken).ConfigureAwait(false), "source unchanged");
                    Check.Equal(changes, (await kit.AgniAsync(rowToken, "check", "a.agni").ConfigureAwait(false)).ExitCode, "the same approval stays in force");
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

}
