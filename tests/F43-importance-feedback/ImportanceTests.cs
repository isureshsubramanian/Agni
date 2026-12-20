using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.ImportanceFeedback;

internal static class ImportanceTests
{
    private const string Flag =
        "\"reReview\": [ { \"function\": \"withdraw\", \"promise\": \"ensures result >= 0\", \"stop\": \"" + EnsuresStop + "\" } ]";

    private static IReadOnlyList<Diagnostic> LockBank(string extra)
    {
        string source = File.ReadAllText(FeedbackKit.SamplePath(Bank));
        var file = new SourceFile(Bank, source);
        return ApprovalLock.Compare(SheetBuilder.Build(Parser.Parse(file)), Approved(BankBaselineJson(extra)), file);
    }

    private static void Unusable(string extra, string problem)
    {
        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(BankBaselineJson(extra));
        Check.True(baseline is null, "the baseline is refused: " + extra);
        Check.Contains(problem, string.Join("; ", problems));
    }

    [Test(Smoke = true)]
    private static async Task The_baseline_reads_the_important_list_and_the_re_review_flags(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson("\"important\": [\"withdraw\", \"deposit\"],\n" + Flag));
        Check.SameItems(["withdraw", "deposit"], [.. baseline.Important], "important functions");
        Check.Equal(1, baseline.Flags.Count, "one flag");
        Check.Equal(new ReReviewFlag("withdraw", "ensures result >= 0", EnsuresStop), baseline.Flags[0], "the flag");
        Baseline plain = Approved(BankBaselineJson(string.Empty));
        Check.Equal(0, plain.Important.Count + plain.Flags.Count + plain.Quality.Count, "a baseline without them has none");
    }

    [Test]
    private static async Task Malformed_baseline_fields_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string BaselineFields, string Problem)[] rows =
        [
            ("important is not a list", "\"important\": \"withdraw\"", "its \"important\" is not a list of function names"),
            ("numeric function", "\"important\": [7]", "an entry of \"important\" is not a function name"),
            ("empty function", "\"important\": [\"\"]", "an entry of \"important\" is not a function name"),
            ("duplicate function", "\"important\": [\"withdraw\", \"withdraw\"]", "the function withdraw is listed as important twice"),
            ("re-review is not a list", "\"reReview\": {}", "its \"reReview\" is not a list"),
            ("incomplete flag", "\"reReview\": [ { \"function\": \"withdraw\" } ]", "an entry of \"reReview\" has no \"function\", \"promise\" and \"stop\""),
            ("quality is not an object", "\"quality\": []", "quality must be an object"),
            ("incomplete quality", "\"quality\": { \"withdraw\": {} }", "invalid quality record for withdraw"),
            ("invalid quality fingerprint", """ "quality": { "withdraw": { "promiseFingerprint": "old", "checksRun": true, "secondOpinion": null, "findings": {} } } """, "invalid or duplicate quality record for withdraw"),
        ];
        foreach (var (label, baselineFields, problem) in rows)
        {
            try
            {
                Unusable(baselineFields, problem);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Approval_lock_checks_important_functions(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("missing approvals", The_lock_refuses_an_important_function_with_one_approval),
            ("multiple functions", Each_important_function_is_refused_on_its_own),
            ("unknown function", An_important_name_with_no_function_is_refused),
            ("flag alone", A_re_review_flag_alone_does_not_refuse_the_file),
            ("seen all leaves an impossible requirement open", Seen_all_leaves_an_impossible_requirement_open),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task The_lock_refuses_an_important_function_with_one_approval(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic diagnostic = Only(LockBank("\"important\": [\"withdraw\"]"), DiagnosticCodes.ImportantNeedsTwoApprovals);
        Check.Equal(Severity.Error, diagnostic.Severity, "an error");
        Check.Equal("withdraw", Underlined(diagnostic), "points at the function name");
        Check.Contains("withdraw is listed as important in feedback-bank.baseline.json and has 0 approval names.", diagnostic.Message);
    }

    private static async Task Each_important_function_is_refused_on_its_own(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<Diagnostic> diagnostics = LockBank("\"important\": [\"deposit\", \"withdraw\"]");
        Check.Equal("AGNI3100, AGNI3100", string.Join(", ", diagnostics.Select(static d => d.Code)), "one refusal each");
        Check.SameItems(["withdraw", "deposit"], [.. diagnostics.Select(Underlined)], "both names");
    }

    private static async Task An_important_name_with_no_function_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic diagnostic = Only(LockBank("\"important\": [\"transfer\"]"), DiagnosticCodes.ImportantFunctionUnknown);
        Check.Equal(0, diagnostic.Location.Span.Start, "at the start of the file");
        Check.Contains("feedback-bank.baseline.json lists transfer as important, but this file has no function transfer.", diagnostic.Message);
    }

    private static async Task Seen_all_leaves_an_impossible_requirement_open(CancellationToken cancellationToken)
    {
        const string FileName = "never.agni";
        const string Source = "fn keep(x: Int) -> Int\n    requires x >= 0\n    ensures x >= 0\n{\n    return x\n}\n\n"
            + "fn never(x: Int) -> Int\n    requires x > 0 and x < 0\n    ensures result == x\n{\n    return x\n}\n";
        using CliKit kit = CliKit.Open("f43-seen-all-impossible");
        await kit.WriteAsync(FileName, Source, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve").ConfigureAwait(false)).ExitCode, "first approval");
        ProcessResult spec = await kit.AgniAsync(cancellationToken, "spec", FileName, "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(spec.Output);
        JsonElement[] findings = [.. json.RootElement.GetProperty("findings").EnumerateArray().Select(static f => f.Clone())];
        string impossible = findings.Single(static f => f.GetProperty("kind").GetString() == "impossible-requires").GetProperty("id").GetString()!;
        string[] others = [.. findings.Where(static f => f.GetProperty("kind").GetString() is not ("impossible-requires" or "not-checked")).Select(static f => f.GetProperty("id").GetString()!)];
        Check.True(others.Length > 0, "keep has a finding to mark: " + spec.Output);

        ProcessResult all = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve", "--by", "Asha", "--seen", "all").ConfigureAwait(false);
        Check.Equal(0, all.ExitCode, all.Error);
        ProcessResult after = await kit.AgniAsync(cancellationToken, "spec", FileName).ConfigureAwait(false);
        Check.Equal(1, after.ExitCode, "the impossible requirement stays open");
        Check.DoesNotContain(" (marked as seen)\n    id: " + impossible + "\n", after.Output);
        Check.True(others.All(id => after.Output.Contains(" (marked as seen)\n    id: " + id + "\n", StringComparison.Ordinal)), "every other finding is marked: " + after.Output);
        string text = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "never.baseline.json"), cancellationToken).ConfigureAwait(false);
        Check.True(Baseline.Read(text).Baseline!.Quality.GetValueOrDefault("never")?.Findings.ContainsKey(impossible) != true, "the impossible requirement is not recorded");

        SyntaxTree tree = Parser.Parse(new SourceFile(FileName, Source));
        SheetFunction never = SheetBuilder.Build(tree, checkedFile: Checker.Check(tree)).Functions.First(static f => f.Name == "never");
        var opinion = new SecondOpinionRecord(SecondOpinion.PromiseFingerprint(new SpecSource(FileName, Source), "never")!, "recorded-a", "recorded-b", SecondOpinionRecord.Agree, []);
        var record = new QualityRecord(QualityRecord.Fingerprint(never), true, opinion,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [impossible] = [] });
        JsonObject root = JsonNode.Parse(text)!.AsObject();
        root["important"] = new JsonArray("never");
        root["quality"]!["never"] = JsonSerializer.SerializeToNode(record, QualityRecord.JsonOptions);
        await kit.WriteAsync("never.baseline.json", root.ToJsonString(), cancellationToken).ConfigureAwait(false);
        ProcessResult important = await kit.AgniAsync(cancellationToken, "contracts", FileName, "--approve", "--by", "Asha", "--seen", "all").ConfigureAwait(false);
        Check.Equal(1, important.ExitCode, "approval of the important function still waits: " + important.Error);
        Check.Contains(impossible, important.Error);
        string now = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "never.baseline.json"), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, Baseline.Read(now).Baseline!.Quality["never"].Findings[impossible].Count, "all does not mark the impossible requirement of an important function");
    }

    private static async Task A_re_review_flag_alone_does_not_refuse_the_file(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, LockBank(Flag).Count, "a flag waits in the audit; it does not stop check, build or run");
    }

    [Test(Smoke = true)]
    private static async Task Runtime_stops_are_matched_to_promises(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("broken promise", A_stop_line_of_a_broken_promise_names_the_promise_to_flag),
            ("unrelated stop", Other_stops_flag_nothing),
            ("last stop line", The_last_stop_line_is_found_among_other_output),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_stop_line_of_a_broken_promise_names_the_promise_to_flag(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson(string.Empty));
        Check.Equal(new ReReviewFlag("withdraw", "ensures result >= 0", EnsuresStop), Importance.FlagFor(EnsuresStop, baseline), "a broken ensures");
        const string Requires = "Agni stopped the program: the caller broke the promise requires amount > 0 of deposit at main.agni:12:15";
        Check.Equal(new ReReviewFlag("deposit", "requires amount > 0", Requires), Importance.FlagFor(Requires, baseline), "a broken requires flags the promise of the function called");
    }

    private static async Task Other_stops_flag_nothing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson(string.Empty));
        string[] lines =
        [
            "Agni stopped the program: whole-number overflow in balance - amount at feedback-bank.agni:6:12",
            "Agni stopped the program: assert failed in total > 0 at main.agni:9:5",
            "Agni stopped the program: withdraw broke its promise ensures result > 0 at main.agni:6:5",
            "Agni stopped the program: deposit broke its promise ensures result >= 0 at main.agni:6:5",
            "withdraw broke its promise ensures result >= 0 at main.agni:6:5",
            "Agni stopped the program: withdraw broke its promise ensures result >= 0",
        ];
        foreach (string line in lines)
        {
            Check.True(Importance.FlagFor(line, baseline) is null, "no flag for: " + line);
        }
    }

    private static async Task The_last_stop_line_is_found_among_other_output(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string error = "a warning\r\n" + EnsuresStop + "\r\nlater text\n";
        Check.Equal(EnsuresStop, Importance.LastStopLine(error), "the stop line");
        Check.True(Importance.LastStopLine("nothing stopped\n") is null, "no stop line");
    }

    [Test]
    private static async Task The_codes_are_documented_in_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("AGNI3100", DiagnosticCodes.ImportantNeedsTwoApprovals.Code, "two approvals");
        Check.Equal("AGNI3101", DiagnosticCodes.ImportantFunctionUnknown.Code, "unknown function");
        Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "the code list stays valid");
        Check.Contains("two different names", DiagnosticCodes.ImportantNeedsTwoApprovals.Explanation);
    }

    [Test]
    private static async Task Approval_counts_use_distinct_trimmed_names(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string BaselineFields, int Refusals)[] rows =
        [
            ("one name", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\"]}", 1),
            ("two names", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Ben\"]}", 0),
            ("duplicate names", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Asha\"]}", 1),
            ("case-sensitive", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"asha\"]}", 0),
            ("trimmed duplicates", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\" Asha \",\"Asha\"]}", 1),
            ("three names", "\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Ben\",\"Chen\"]}", 0),
        ];
        foreach (var (label, baselineFields, refusals) in rows)
        {
            Check.Equal(refusals, LockBank(baselineFields).Count, label + " approval count");
        }
    }

    [Test]
    private static async Task Approval_names_must_be_valid(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Name, bool Valid)[] rows =
        [
            ("empty", "", false),
            ("blank", " ", false),
            ("control character", "A\nB", false),
            ("too long", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false),
            ("maximum length", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true),
            ("trimmed", " Asha ", true),
        ];
        foreach (var (label, name, valid) in rows)
        {
            Check.Equal(valid, NamedApprovals.Valid(name), label + " name validation");
        }
    }
}
