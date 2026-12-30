using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.SecondOpinionChecks;

internal static class QualityApprovalTests
{
    private const string FileName = "quality.agni";
    private const string BaselineName = "quality.baseline.json";
    private const string Source = "fn keep(x: Int) -> Int\n    requires x >= 0\n    ensures x >= 0\n{\n    return x\n}\n";

    [Test]
    private static async Task Important_approval_requires_checks_and_a_second_opinion(CancellationToken cancellationToken)
    {
        (string Label, QualityRecord? Record)[] rows =
        [
            ("missing record", null),
            ("missing opinion", Recorded(Source) with { SecondOpinion = null }),
            ("missing checks", Recorded(Source) with { ChecksRun = false }),
            ("unusable opinion", Recorded(Source) with { SecondOpinion = Opinion(Source, SecondOpinionRecord.NotChecked, []) }),
        ];
        foreach ((string label, QualityRecord? record) in rows)
        {
            using CliKit kit = await PrepareAsync(label, important: true, record, cancellationToken).ConfigureAwait(false);
            string before = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
            ProcessResult run = await ApproveAsync(kit, "Asha", cancellationToken).ConfigureAwait(false);
            Check.Equal(1, run.ExitCode, label);
            Check.Contains("AGNI3440", run.Error);
            Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "refusal leaves the baseline intact");
        }
    }

    [Test]
    private static async Task Changing_the_promise_invalidates_the_record_and_findings_can_be_marked_seen(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("stale record and fresh replacement", ChangedPromiseAsync),
            ("two reviewers each mark every finding", ImportantFindingsAsync),
            ("spec saves quality for two reviewers", SavedSpecAsync),
            ("optional mark quiets spec until promise changes", OptionalFindingAsync),
            ("a list of three ids marks each one", ListOfIdsAsync),
            ("all marks every open finding", AllFindingsAsync),
            ("an unknown id in a list records nothing", UnknownInListAsync),
        ];
        foreach ((string label, Func<CancellationToken, Task> checkCase) in rows)
        {
            await TestRows.RunAsync(label, checkCase, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ChangedPromiseAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await PrepareAsync("stale-quality", important: true, Recorded(Source), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await ApproveAsync(kit, "Asha", cancellationToken).ConfigureAwait(false)).ExitCode, "initial approval");
        string changed = Source.Replace("ensures x >= 0", "ensures result == x", StringComparison.Ordinal);
        await kit.WriteAsync(FileName, changed, cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await ApproveAsync(kit, "Ben", cancellationToken).ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "stale record");
        Check.Contains("AGNI3440", refused.Error);

        JsonObject root = JsonNode.Parse(await ReadAsync(kit, cancellationToken).ConfigureAwait(false))!.AsObject();
        root["quality"]!["keep"] = JsonSerializer.SerializeToNode(Recorded(changed), QualityRecord.JsonOptions);
        await kit.WriteAsync(BaselineName, root.ToJsonString(), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await ApproveAsync(kit, "Ben", cancellationToken).ConfigureAwait(false)).ExitCode, "fresh checks");
        Check.SameItems(["Ben"], [.. Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!.Approvals["keep"]], "old approval was cleared");
    }

    private static async Task ImportantFindingsAsync(CancellationToken cancellationToken)
    {
        const string First = "keep-second-opinion-abcd";
        const string Second = "keep-case-gap-1234";
        QualityRecord record = Recorded(Source) with
        {
            SecondOpinion = Opinion(Source, SecondOpinionRecord.Differ, [("x", "0")]),
            Findings = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [First] = [], [Second] = [] },
        };
        using CliKit kit = await PrepareAsync("finding-names", important: true, record, cancellationToken).ConfigureAwait(false);
        (string Reviewer, string Id, int Exit)[] marks =
        [
            ("Asha", First, 1),
            (" Asha ", First, 1),
            ("Asha", Second, 1),
            ("Ben", First, 1),
            ("Ben", Second, 0),
        ];
        foreach ((string reviewer, string id, int exit) in marks)
        {
            ProcessResult run = await ApproveAsync(kit, reviewer, cancellationToken, "--seen", id).ConfigureAwait(false);
            Check.Equal(exit, run.ExitCode, reviewer + " " + id + " " + run.Error);
            if (exit != 0)
            {
                Check.Contains("AGNI3441", run.Error);
                Baseline pending = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
                Check.Equal(0, pending.Approvals.Count, "marking alone does not approve");
            }
        }

        Check.Equal(0, (await ApproveAsync(kit, "Asha", cancellationToken).ConfigureAwait(false)).ExitCode, "first reviewer completes approval");
        Baseline baseline = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.SameItems(["Asha", "Ben"], [.. baseline.Approvals["keep"].Order(StringComparer.Ordinal)], "both reviewers approved");
        Check.SameItems(["Asha", "Ben"], [.. baseline.Quality["keep"].Findings[First]], "distinct names only");
        Check.Equal(("x", "0"), baseline.Quality["keep"].SecondOpinion!.Inputs[0], "recorded disagreement survives approval");
        Check.Equal(SecondOpinionRecord.Differ, baseline.Quality["keep"].SecondOpinion!.Outcome, "recorded outcome survives approval");
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "check", FileName).ConfigureAwait(false)).ExitCode, "two approvals unlock the file");
    }

    private static async Task SavedSpecAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await PrepareAsync("spec-quality", important: true, null, cancellationToken).ConfigureAwait(false);
        string path = await kit.WriteAsync(FileName, new string('/', 2) + " Keeps a nonnegative input.\n" + Source, cancellationToken).ConfigureAwait(false);
        string original = (await ReadAsync(kit, cancellationToken).ConfigureAwait(false))[..^1] + ",\r\n  \"ownerNote\" : \"é\",\"extra\" : [ 1, 2 ]\r\n";
        await kit.WriteAsync(BaselineName, original + "}\r\n", cancellationToken).ConfigureAwait(false);

        await SpecWithModelsAsync(path, [], cancellationToken, expected: 2).ConfigureAwait(false);
        Baseline missing = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.True(missing.Quality["keep"].ChecksRun, "checks are saved without models");
        Check.True(missing.Quality["keep"].SecondOpinion is null, "no model opinion was saved");
        ProcessResult blocked = await ApproveAsync(kit, "Asha", cancellationToken).ConfigureAwait(false);
        Check.Contains("AGNI3440", blocked.Error);
        Check.Contains("keep needs a usable second opinion for its current promise before approval.", blocked.Error);

        RecordedModelConnection a = Model("recorded-a", "ensures x >= 0");
        var unavailable = new RecordedModelConnection("unavailable", Array.Empty<string>());
        await SpecWithModelsAsync(path, [a, unavailable], cancellationToken).ConfigureAwait(false);
        Baseline failedOpinion = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.True(failedOpinion.Quality["keep"].ChecksRun, "checks survive a model error");
        Check.True(failedOpinion.Quality["keep"].SecondOpinion is null, "model failure leaves no opinion");
        await SpecWithModelsAsync(path, [a, Model("recorded-b", "ensures result == x")], cancellationToken).ConfigureAwait(false);
        string saved = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.True(saved.StartsWith(original + ",\"quality\": ", StringComparison.Ordinal), "original baseline bytes are intact");
        Check.True(saved.EndsWith("}\r\n", StringComparison.Ordinal), "original line ending is intact");
        Baseline checkedBaseline = Baseline.Read(saved).Baseline!;
        QualityRecord record = checkedBaseline.Quality["keep"];
        Check.Equal(0, checkedBaseline.Approvals.Count, "spec does not approve");
        Check.Equal(SecondOpinionRecord.Differ, record.SecondOpinion!.Outcome, "recorded model disagreement");
        string[] ids = [.. record.Findings.Keys];
        Check.True(ids.Any(id => id.Contains("-" + SecondOpinion.FindingKind + "-", StringComparison.Ordinal)), "model finding was saved");

        ProcessResult asha = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(1, asha.ExitCode, asha.Error);
        Check.Contains("AGNI3441", asha.Error);
        Check.Contains("Recorded Asha as having seen", asha.Error);
        Baseline pending = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.Equal(0, pending.Approvals.Count, "first reviewer is waiting for the second");
        Check.True(ids.All(id => pending.Quality["keep"].Findings[id].SequenceEqual(["Asha"])), "first reviewer's marks are saved");
        await SpecWithModelsAsync(path, [], cancellationToken, expected: 2).ConfigureAwait(false);
        Baseline kept = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.Equal(SecondOpinionRecord.Differ, kept.Quality["keep"].SecondOpinion!.Outcome, "a run without models keeps the saved opinion");
        Check.True(ids.All(id => kept.Quality["keep"].Findings[id].SequenceEqual(["Asha"])), "a run without models keeps the marks");

        await SpecWithModelsAsync(path, [a, Model("recorded-b", "ensures x >= 0")], cancellationToken, expected: 0).ConfigureAwait(false);
        Baseline refreshed = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        var open = refreshed.Quality["keep"].Findings;
        Check.True(open.Count > 0 && open.Count < ids.Length, "the resolved model findings were dropped");
        Check.True(open.All(finding => ids.Contains(finding.Key, StringComparer.Ordinal) && finding.Value.SequenceEqual(["Asha"])),
            "the remaining findings keep their recorded reviewer");

        ProcessResult ben = await ApproveAsync(kit, "Ben", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(0, ben.ExitCode, ben.Error);
        Baseline approved = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.SameItems(["Ben"], [.. approved.Approvals["keep"]], "Ben's approval was saved");
        Check.True(approved.Quality["keep"].Findings.Values.All(names => names.SequenceEqual(["Asha", "Ben"])),
            "both reviewers acknowledged every open finding");

        string baselinePath = Path.Combine(kit.Folder, BaselineName);
        string before = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
        bool refused = false;
        try
        {
            await Baseline.WriteTextAtomicallyAsync(baselinePath, "{}", before + " ", cancellationToken).ConfigureAwait(false);
        }
        catch (BaselineChangedException)
        {
            refused = true;
        }

        Check.True(refused, "a baseline changed since it was read is not overwritten");
        Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "the changed baseline is left as it was");

        JsonObject withoutQuality = JsonNode.Parse(before)!.AsObject();
        _ = withoutQuality.Remove("quality");
        _ = withoutQuality.Remove("approvalFingerprint");
        before = withoutQuality.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        await kit.WriteAsync(BaselineName, before, cancellationToken).ConfigureAwait(false);
        File.SetAttributes(baselinePath, FileAttributes.ReadOnly);
        try
        {
            string unsaved = await SpecWithModelsAsync(path, [], cancellationToken, expected: 2).ConfigureAwait(false);
            Check.Contains("The quality results were not saved in " + BaselineName, unsaved);
        }
        finally
        {
            File.SetAttributes(baselinePath, FileAttributes.Normal);
        }

        Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "a read-only baseline is left as it was");
    }

    private static RecordedModelConnection Model(string name, string promise) =>
        new(name, request => request.Purpose switch
        {
            SecondOpinion.Purpose => promise,
            ReadBack.ReadPurpose => "The input stays nonnegative.",
            _ => "yes, both keep the input nonnegative",
        });

    private static async Task<string> SpecWithModelsAsync(string path, IReadOnlyList<IModelConnection> connections, CancellationToken cancellationToken, int expected = 1)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using IDisposable models = SpecModels.UseOnly(connections);
        int code = await AgniCommandLine.RunAsync(["spec", path, "--second-opinion"], output, error, cancellationToken).ConfigureAwait(false);
        Check.Equal(expected, code, output.ToString() + error.ToString());
        return error.ToString();
    }

    private static async Task<CliKit> ImportantWithFindingsAsync(string label, CancellationToken cancellationToken, params string[] ids)
    {
        var findings = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            findings[id] = [];
        }

        QualityRecord record = Recorded(Source) with { Findings = findings };
        return await PrepareAsync(label, important: true, record, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ListOfIdsAsync(CancellationToken cancellationToken)
    {
        string[] ids = ["keep-case-gap-1111", "keep-case-gap-2222", "keep-second-opinion-3333"];
        using CliKit kit = await ImportantWithFindingsAsync("seen-list", cancellationToken, ids).ConfigureAwait(false);
        ProcessResult asha = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", string.Join(',', ids)).ConfigureAwait(false);
        Check.Equal(1, asha.ExitCode, "one reviewer is not enough: " + asha.Error);
        Check.Contains("Recorded Asha as having seen " + string.Join(", ", ids) + ".", asha.Error);
        Baseline pending = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.True(ids.All(id => pending.Quality["keep"].Findings[id].SequenceEqual(["Asha"])), "each id is recorded one by one");
        Check.Equal(0, pending.Approvals.Count, "marking alone does not approve");
        ProcessResult ben = await ApproveAsync(kit, "Ben", cancellationToken, "--seen", ids[2] + "," + ids[0] + "," + ids[1]).ConfigureAwait(false);
        Check.Equal(0, ben.ExitCode, ben.Error);
        Baseline baseline = Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!;
        Check.True(ids.All(id => baseline.Quality["keep"].Findings[id].SequenceEqual(["Asha", "Ben"])), "both names on every id");
    }

    private static async Task AllFindingsAsync(CancellationToken cancellationToken)
    {
        string[] ids = ["keep-case-gap-1111", "keep-second-opinion-3333"];
        using CliKit kit = await ImportantWithFindingsAsync("seen-all", cancellationToken, ids).ConfigureAwait(false);
        ProcessResult asha = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(1, asha.ExitCode, "one reviewer is not enough: " + asha.Error);
        Check.Contains("Recorded Asha as having seen " + string.Join(", ", ids) + ".", asha.Error);
        ProcessResult ben = await ApproveAsync(kit, "Ben", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(0, ben.ExitCode, ben.Error);
        string approved = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
        Baseline baseline = Baseline.Read(approved).Baseline!;
        Check.True(ids.All(id => baseline.Quality["keep"].Findings[id].SequenceEqual(["Asha", "Ben"])), "both names on every id");
        ProcessResult again = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(0, again.ExitCode, "all with nothing open is not an error: " + again.Error);
        Check.DoesNotContain("Recorded", again.Error);
        Check.Equal(Baseline.Read(approved).Baseline!.Quality["keep"].Findings.Count,
            Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!.Quality["keep"].Findings.Count, "nothing new recorded");

        using CliKit bare = await PrepareAsync("seen-all-none", important: true, Recorded(Source), cancellationToken).ConfigureAwait(false);
        ProcessResult none = await ApproveAsync(bare, "Asha", cancellationToken, "--seen", "all").ConfigureAwait(false);
        Check.Equal(0, none.ExitCode, "no findings at all: " + none.Error);
        Check.Equal(0, Baseline.Read(await ReadAsync(bare, cancellationToken).ConfigureAwait(false)).Baseline!.Quality["keep"].Findings.Count, "records nothing");
    }

    private static async Task UnknownInListAsync(CancellationToken cancellationToken)
    {
        const string Known = "keep-case-gap-1111";
        using CliKit kit = await ImportantWithFindingsAsync("seen-unknown", cancellationToken, Known).ConfigureAwait(false);
        string before = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", Known + ",nope-1,nope-2").ConfigureAwait(false);
        Check.Equal(2, run.ExitCode, "usage error: " + run.Error);
        Check.Contains("AGNI3441", run.Error);
        Check.Contains("'nope-1', 'nope-2'", run.Error);
        Check.DoesNotContain("'" + Known + "'", run.Error);
        Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "nothing recorded");
        ProcessResult json = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", "nope-3," + Known, "--json").ConfigureAwait(false);
        Check.Equal(2, json.ExitCode, "usage error in JSON");
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal("usage-error", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Contains("'nope-3'", doc.RootElement.GetProperty("problems")[0].GetString()!);
        Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "nothing recorded in JSON either");
        foreach (string malformed in new[] { Known + ",,x", "all," + Known, "," })
        {
            ProcessResult bad = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", malformed).ConfigureAwait(false);
            Check.Equal(2, bad.ExitCode, "malformed list " + malformed);
            Check.Contains("AGNI3441", bad.Error);
        }

        Check.Equal(before, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "malformed lists record nothing");
    }

    private static async Task OptionalFindingAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await PrepareAsync("optional-marks", important: false, null, cancellationToken).ConfigureAwait(false);
        ProcessResult spec = await kit.AgniAsync(cancellationToken, "spec", FileName, "--json").ConfigureAwait(false);
        Check.Equal(1, spec.ExitCode, "unmarked finding");
        using JsonDocument json = JsonDocument.Parse(spec.Output);
        string[] ids = [.. json.RootElement.GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("id").GetString()!)];
        string id = ids[0];
        ProcessResult invalid = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--seen", id).ConfigureAwait(false);
        Check.Equal(2, invalid.ExitCode, "mark needs approval and a name");
        Check.Contains("AGNI3441", invalid.Error);
        ProcessResult unknown = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", "unknown").ConfigureAwait(false);
        Check.Equal(1, unknown.ExitCode, "unknown id");
        Check.Contains("AGNI3441", unknown.Error);
        ProcessResult marked = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", id).ConfigureAwait(false);
        Check.Equal(0, marked.ExitCode, marked.Error);
        if (ids.Length > 1)
        {
            ProcessResult partly = await kit.AgniAsync(cancellationToken, "spec", FileName).ConfigureAwait(false);
            Check.Equal(1, partly.ExitCode, "an unmarked finding still counts");
            Check.Contains(SpecMark(id), partly.Output);
        }

        foreach (string other in ids.Skip(1))
        {
            ProcessResult more = await ApproveAsync(kit, "Asha", cancellationToken, "--seen", other).ConfigureAwait(false);
            Check.Equal(0, more.ExitCode, other + " " + more.Error);
        }

        string beforeSpec = await ReadAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult quiet = await kit.AgniAsync(cancellationToken, "spec", FileName).ConfigureAwait(false);
        Check.Equal(0, quiet.ExitCode, "marked finding is quiet: " + quiet.Output);
        Check.True(ids.All(i => quiet.Output.Contains(SpecMark(i), StringComparison.Ordinal)), "every marked finding is still shown as seen");
        Check.Equal(beforeSpec, await ReadAsync(kit, cancellationToken).ConfigureAwait(false), "spec is read-only");

        string changed = Source.Replace("requires x >= 0", "requires x >= -1", StringComparison.Ordinal)
            .Replace("ensures x >= 0", "ensures x >= -1", StringComparison.Ordinal);
        await kit.WriteAsync(FileName, changed, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, (await kit.AgniAsync(cancellationToken, "spec", FileName).ConfigureAwait(false)).ExitCode, "new promise is unmarked");
        Check.Equal(0, (await ApproveAsync(kit, "Asha", cancellationToken).ConfigureAwait(false)).ExitCode, "optional findings do not block approval");
        Check.Equal(0, Baseline.Read(await ReadAsync(kit, cancellationToken).ConfigureAwait(false)).Baseline!.Quality.Count, "approval drops the stale record");
    }

    private static string SpecMark(string id) => " (marked as seen)\n    id: " + id + "\n";

    private static QualityRecord Recorded(string source)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile(FileName, source));
        SheetFunction function = SheetBuilder.Build(tree, checkedFile: Checker.Check(tree)).Functions[0];
        return new QualityRecord(QualityRecord.Fingerprint(function), true, Opinion(source, SecondOpinionRecord.Agree, []),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
    }

    private static SecondOpinionRecord Opinion(string source, string outcome, IReadOnlyList<(string Name, string Value)> inputs) =>
        new(SecondOpinion.PromiseFingerprint(new SpecSource(FileName, source), "keep")!, "recorded-a", "recorded-b", outcome, inputs);

    private static async Task<CliKit> PrepareAsync(string label, bool important, QualityRecord? record, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(label);
        await kit.WriteAsync(FileName, Source, cancellationToken).ConfigureAwait(false);
        ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false);
        Check.Equal(0, approval.ExitCode, approval.Error);
        JsonObject baseline = JsonNode.Parse(await ReadAsync(kit, cancellationToken).ConfigureAwait(false))!.AsObject();
        if (important)
        {
            baseline["important"] = new JsonArray("keep");
        }

        if (record is not null)
        {
            baseline["quality"] = new JsonObject { ["keep"] = JsonSerializer.SerializeToNode(record, QualityRecord.JsonOptions) };
        }

        await kit.WriteAsync(BaselineName, baseline.ToJsonString(), cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static Task<string> ReadAsync(CliKit kit, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(kit.Folder, BaselineName), cancellationToken);

    private static Task<ProcessResult> ApproveAsync(CliKit kit, string name, CancellationToken cancellationToken, params string[] options) =>
        kit.AgniAsync(cancellationToken, ["contracts", FileName, "--approve", "--by", name, .. options]);
}
