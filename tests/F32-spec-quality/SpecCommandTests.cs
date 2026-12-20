using System.Text.Json;
using Agni.Cli;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;

namespace Agni.Tests.SpecQuality;

internal static class SpecCommandTests
{
    private static readonly string Note = new('/', 2);

    private static readonly string EmptyPromise =
        "fn empty_promise(x: Int) -> Int\n    requires x >= 0\n    ensures x >= 0\n{\n    return x\n}\n";

    private static readonly string RequiresOnly =
        "fn halve(x: Int) -> Int\n    requires x >= 0\n{\n    return x / 2\n}\n";

    private static readonly string Impossible =
        "fn impossible(x: Int) -> Int\n    requires x > 10\n    requires x < 5\n    ensures result == x\n{\n    return x\n}\n";

    private static readonly string Inc =
        Note + " Adds one to a number below one hundred.\nfn inc(n: Int) -> Int\n    requires n < 100\n    ensures result == n + 1\n{\n    return n + 1\n}\n";

    private static Task<string> ReadStepAsync(CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F32-spec-quality", "Samples", "step.agni"), cancellationToken);

    private sealed record SpecRun(int Code, string Out, string Err);

    private static async Task<SpecRun> SpecAsync(
        string text,
        IReadOnlyList<IModelConnection> connections,
        CancellationToken cancellationToken,
        params string[] options)
    {
        using CliKit kit = CliKit.Open("f32-spec-command");
        string path = await kit.WriteAsync("spec.agni", text, cancellationToken).ConfigureAwait(false);
        return await RunAsync(connections, ["spec", path, .. options], cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SpecRun> RunAsync(IReadOnlyList<IModelConnection> connections, string[] args, CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using IDisposable models = SpecModels.UseOnly(connections);
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return new SpecRun(code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    private static string[] FindingIds(string json, string kind)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return [.. doc.RootElement.GetProperty("findings").EnumerateArray()
            .Where(f => f.GetProperty("kind").GetString() == kind)
            .Select(static f => f.GetProperty("id").GetString()!)];
    }

    private static RecordedModelConnection Model(string name, string promise) =>
        new(name, request => request.Purpose switch
        {
            SecondOpinion.Purpose => promise,
            ReadBack.ReadPurpose => "Guarantees the result is one more than n.",
            _ => "yes, both say the result is n plus one",
        });

    [Test]
    private static async Task Score_words(CancellationToken cancellationToken)
    {
        await WrongVersionScoreTests.CheckScoresAsync(cancellationToken).ConfigureAwait(false);
        await CaseRows.RunAsync(
            [
                ("all wrong versions caught is strong", static async _ =>
                {
                    await Task.Yield();
                    Check.Equal(SpecScore.Strong, SpecScore.Word(4, 4), "word");
                    Check.Equal("caught 4 of 4 wrong versions: strong", SpecScore.Text(4, 4), "text");
                }),
                ("exactly half caught is fair", static async _ =>
                {
                    await Task.Yield();
                    Check.Equal(SpecScore.Fair, SpecScore.Word(2, 4), "word");
                }),
                ("more than half caught is fair", static async _ =>
                {
                    await Task.Yield();
                    Check.Equal("caught 3 of 5 wrong versions: fair", SpecScore.Text(3, 5), "text");
                }),
                ("fewer than half caught is weak", static async _ =>
                {
                    await Task.Yield();
                    Check.Equal(SpecScore.Weak, SpecScore.Word(1, 4), "word");
                    Check.Equal("caught 0 of 1 wrong version: weak", SpecScore.Text(0, 1), "text");
                }),
                ("no wrong version tried has no word", static async token =>
                {
                    Check.Equal(null, SpecScore.Word(0, 0), "word");
                    SpecRun run = await SpecAsync(RequiresOnly, [], token).ConfigureAwait(false);
                    Check.Contains("  score: " + SpecScore.NoneTried + "\n", run.Out);
                    SpecRun json = await SpecAsync(RequiresOnly, [], token, "--json").ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(json.Out);
                    JsonElement score = doc.RootElement.GetProperty("functions")[0].GetProperty("score");
                    Check.Equal(0, score.GetProperty("tried").GetInt32(), "tried");
                    Check.Equal(JsonValueKind.Null, score.GetProperty("word").ValueKind, "word");
                }),
            ],
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task Examples_shown_in_text_and_json(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text shows the three example cases of each function", static async token =>
                {
                    SpecRun run = await SpecAsync(await ReadStepAsync(token).ConfigureAwait(false), [], token).ConfigureAwait(false);
                    Check.Contains("step: ok\n", run.Out);
                    Check.Contains("  examples:\n", run.Out);
                    string[] lines = [.. run.Out.Split('\n').Where(static l => l.StartsWith("    step-", StringComparison.Ordinal))];
                    Check.Equal(3, lines.Length, "three cases in " + run.Out);
                    Check.True(lines.All(static l => l.Contains("x = ", StringComparison.Ordinal) && l.Contains(" gives ", StringComparison.Ordinal)), "inputs and result");
                }),
                ("json lists the same cases that agni contracts --examples offers", static async token =>
                {
                    using CliKit kit = CliKit.Open("f32-spec-examples");
                    string path = await kit.WriteAsync("step.agni", await ReadStepAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
                    SpecRun spec = await RunAsync([], ["spec", path, "--json"], token).ConfigureAwait(false);
                    SpecRun contracts = await RunAsync([], ["contracts", path, "--examples", "--json"], token).ConfigureAwait(false);
                    using JsonDocument specDoc = JsonDocument.Parse(spec.Out);
                    using JsonDocument contractsDoc = JsonDocument.Parse(contracts.Out);
                    JsonElement[] cases = [.. specDoc.RootElement.GetProperty("functions")[0].GetProperty("examples").EnumerateArray()];
                    Check.Equal(3, cases.Length, "three cases");
                    Check.True(cases.All(static c => c.GetProperty("inputs")[0].GetProperty("name").GetString() == "x" && c.GetProperty("result").GetString()!.Length > 0), "inputs and result");
                    Check.SameItems(
                        contractsDoc.RootElement.GetProperty("functions")[0].GetProperty("cases").EnumerateArray().Select(static c => c.GetProperty("id").GetString()!),
                        cases.Select(static c => c.GetProperty("id").GetString()!),
                        "same ids as agni contracts --examples");
                }),
                ("a function with no example gives the reason", static async token =>
                {
                    SpecRun run = await SpecAsync(Impossible, [], token).ConfigureAwait(false);
                    Check.Contains("  examples: none (", run.Out);
                    SpecRun json = await SpecAsync(Impossible, [], token, "--json").ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(json.Out);
                    JsonElement function = doc.RootElement.GetProperty("functions")[0];
                    Check.Equal(0, function.GetProperty("examples").GetArrayLength(), "no cases");
                    Check.True(function.GetProperty("examplesReason").GetString()!.Length > 0, "reason given");
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Spec_json_shape_and_stable_finding_ids(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("each finding carries exactly id, function, kind, message, suggestion and inputs", static async token =>
                {
                    SpecRun run = await SpecAsync(EmptyPromise + "\n" + Impossible, [], token, "--json").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Failures, run.Code, "exit code");
                    using JsonDocument doc = JsonDocument.Parse(run.Out);
                    JsonElement root = doc.RootElement;
                    Check.Equal("spec", root.GetProperty("command").GetString(), "command");
                    Check.Equal("findings", root.GetProperty("status").GetString(), "status");
                    JsonElement[] findings = [.. root.GetProperty("findings").EnumerateArray()];
                    Check.SameItems(
                        ["says-nothing", "wrong-version", "wrong-version", "wrong-version", "wrong-version", "wrong-version", "wrong-version", "case-gap", "impossible-requires"],
                        findings.Select(static f => f.GetProperty("kind").GetString()!), "kinds");
                    foreach (JsonElement finding in findings)
                    {
                        Check.SameItems(
                            ["id", "function", "kind", "message", "suggestion", "inputs"],
                            finding.EnumerateObject().Select(static p => p.Name),
                            "finding fields");
                        Check.Equal(JsonValueKind.Array, finding.GetProperty("inputs").ValueKind, "inputs is a list");
                        Check.True(finding.GetProperty("id").GetString()!.StartsWith(finding.GetProperty("function").GetString() + "-" + finding.GetProperty("kind").GetString() + "-", StringComparison.Ordinal), "id names function and kind");
                    }

                    Check.SameItems(["empty_promise", "impossible"], root.GetProperty("functions").EnumerateArray().Select(static f => f.GetProperty("name").GetString()!), "functions");
                }),
                ("the same file gives the same ids every run", static async token =>
                {
                    SpecRun first = await SpecAsync(EmptyPromise, [], token, "--json").ConfigureAwait(false);
                    SpecRun second = await SpecAsync(EmptyPromise, [], token, "--json").ConfigureAwait(false);
                    string[] ids = FindingIds(first.Out, "says-nothing");
                    Check.Equal(1, ids.Length, "one finding");
                    Check.SameItems(ids, FindingIds(second.Out, "says-nothing"), "same ids");
                }),
                ("an id does not change when the function moves", static async token =>
                {
                    SpecRun alone = await SpecAsync(EmptyPromise, [], token, "--json").ConfigureAwait(false);
                    SpecRun moved = await SpecAsync(await ReadStepAsync(token).ConfigureAwait(false) + "\n" + EmptyPromise, [], token, "--json").ConfigureAwait(false);
                    Check.SameItems(FindingIds(alone.Out, "says-nothing"), FindingIds(moved.Out, "says-nothing"), "same id after moving");
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Exit_codes_and_usage_errors(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nothing unmarked exits 0", static async token =>
                {
                    SpecRun run = await SpecAsync(await ReadStepAsync(token).ConfigureAwait(false), [], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Success, run.Code, "exit code: " + run.Out + run.Err);
                    Check.Contains("1 function checked: 0 impossible, 0 weak, 0 gaps; 0 suggestions.", run.Out);
                }),
                ("an unmarked finding exits 1", static async token =>
                {
                    SpecRun run = await SpecAsync(EmptyPromise, [], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Failures, run.Code, "exit code");
                    Check.Contains("empty_promise: 8 findings\n  [says-nothing] ", run.Out);
                    Check.Contains("1 function checked: 0 impossible, 1 weak, 1 gap; 8 suggestions.", run.Out);
                }),
                ("impossible requires exits 1", static async token =>
                {
                    SpecRun run = await SpecAsync(Impossible, [], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Failures, run.Code, "exit code");
                    Check.Contains("[impossible-requires] impossible: the requires lines can never all be true", run.Out);
                }),
                ("an entry file that calls a module function gets a score instead of errors", static async token =>
                {
                    using CliKit kit = CliKit.Open("f32-spec-modules");
                    await kit.WriteAsync("values.agni", Note + " Returns the given amount.\npub fn get_value(n: Int) -> Int\n    requires n >= 0\n    ensures result == n\n{\n    return n\n}\n", token).ConfigureAwait(false);
                    string path = await kit.WriteAsync("app.agni", "use values\n\nfn bump(k: Int) -> Int\n    requires k >= 0\n    ensures result == k + 1\n{\n    return values.get_value(k) + 1\n}\n", token).ConfigureAwait(false);
                    SpecRun run = await RunAsync([], ["spec", path], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Success, run.Code, "exit code: " + run.Out + run.Err);
                    Check.DoesNotContain("AGNI", run.Err);
                    Check.Contains("bump: ok\n  score: caught 7 of 7 wrong versions: strong\n", run.Out);
                    Check.DoesNotContain("get_value", run.Out);
                    Check.Contains("1 function checked: 0 impossible, 0 weak, 0 gaps; 0 suggestions.", run.Out);
                }),
                ("usage errors exit 2", static async token =>
                {
                    using CliKit kit = CliKit.Open("f32-spec-usage");
                    string source = await ReadStepAsync(token).ConfigureAwait(false);
                    string path = await kit.WriteAsync("step.agni", source, token).ConfigureAwait(false);
                    SpecRun missing = await RunAsync([], ["spec", Path.Combine(kit.Folder, "missing.agni")], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, missing.Code, "missing file");
                    SpecRun extra = await RunAsync([], ["spec", path, "more"], token).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, extra.Code, "extra word");
                    Check.Equal(source, await File.ReadAllTextAsync(path, token).ConfigureAwait(false), "file unchanged");
                }),
                ("second opinion: fewer than two connections exit 2; agreement exits 0; disagreement exits 1", static async token =>
                {
                    SpecRun none = await SpecAsync(Inc, [], token, "--second-opinion").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, none.Code, "no connection");
                    Check.Contains(SecondOpinionRun.FewerThanTwoConnections, none.Err);
                    Check.Equal(string.Empty, none.Out, "nothing else written");
                    RecordedModelConnection lone = Model("alpha", "ensures result == n + 1");
                    SpecRun one = await SpecAsync(Inc, [lone], token, "--second-opinion").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, one.Code, "one connection");
                    Check.Equal(0, lone.Requests.Count, "nothing asked");

                    SpecRun agree = await SpecAsync(Inc, [Model("alpha", "ensures result == n + 1"), Model("beta", "ensures n + 1 == result")], token, "--second-opinion").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Success, agree.Code, "agree: " + agree.Out + agree.Err);
                    Check.Contains("  second opinion: agree (alpha, beta)\n", agree.Out);

                    SpecRun differ = await SpecAsync(Inc, [Model("alpha", "ensures result == n + 1"), Model("beta", "ensures result == n + 2")], token, "--second-opinion", "--json").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Failures, differ.Code, "differ");
                    Check.True(FindingIds(differ.Out, SecondOpinion.FindingKind).Length > 0, "second-opinion finding in " + differ.Out);
                }),
            ],
            cancellationToken);
}
