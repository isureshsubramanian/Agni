using Agni.Lock;
using Agni.SpecQuality;
using Agni.TestRunner;
using Agni.Tests.Foundation;

namespace Agni.Tests.SecondOpinionChecks;

internal static class SecondOpinionTests
{
    private static readonly string Note = new('/', 2);

    private static string Inc(string promise) =>
        Note + " Adds one to a number below one hundred.\nfn inc(n: Int) -> Int\n    requires n < 100\n" + promise + "{\n    return n + 1\n}\n";

    private static string Exact => Inc("    ensures result == n + 1\n");

    private static string Half =>
        Note + " Halves a number that is not negative, or gives nothing.\nfn half(n: Int) -> Int?\n    ensures result == None or n >= 0\n{\n"
        + "    if n < 0 {\n        return None\n    }\n    return Some(n / 2)\n}\n";

    private static string Light =>
        "choice Light {\n    Red\n    Green\n}\n\n"
        + Note + " Picks green when go is true.\nfn light(go: Bool) -> Light\n    ensures result == Red or result == Green\n{\n"
        + "    if go {\n        return Green\n    }\n    return Red\n}\n";

    private static string Larger =>
        Note + " Gives the larger of two numbers.\nfn larger(a: Int, b: Int) -> Int\n    ensures result >= a and result >= b\n    ensures result == a or result == b\n{\n"
        + "    if a > b {\n        return a\n    }\n    return b\n}\n";

    private static SpecSource Source(string text) => new("opinion.agni", text);

    private static async Task<(SecondOpinionRunResult Run, RecordedModelConnection A, RecordedModelConnection B)> AskAsync(
        string text,
        string function,
        string[] repliesA,
        string[] repliesB,
        CancellationToken cancellationToken)
    {
        var a = new RecordedModelConnection("alpha", repliesA);
        var b = new RecordedModelConnection("beta", repliesB);
        SecondOpinionRunResult run = await SecondOpinionRun.RunAsync(Source(text), function, [a, b], new SpecBudget(), cancellationToken).ConfigureAwait(false);
        return (run, a, b);
    }

    private static SecondOpinionRecord Only(SecondOpinionRunResult run)
    {
        Check.Equal(1, run.Records.Count, "one record");
        return run.Records[0];
    }

    private static string Inputs(IReadOnlyList<(string Name, string Value)> inputs) =>
        string.Join(", ", inputs.Select(static i => i.Name + " = " + i.Value));

    private static string Describe(SecondOpinionRecord record) =>
        record.Outcome + " (" + record.Reason + "; " + string.Join(" | ", record.Comparisons.Select(c => c.First + " vs " + c.Second + ": " + c.Answer + " " + c.Reason + " " + Inputs(c.Inputs))) + ")";

    private static async Task ExpectAgree(string text, string function, string replyA, string replyB, CancellationToken cancellationToken)
    {
        (SecondOpinionRunResult run, _, _) = await AskAsync(text, function, [replyA], [replyB], cancellationToken).ConfigureAwait(false);
        SecondOpinionRecord record = Only(run);
        Check.Equal(SecondOpinionRecord.Agree, record.Outcome, "outcome " + Describe(record));
        Check.Equal(3, record.Comparisons.Count, "A with B and each with the file");
        Check.Equal(0, record.Findings.Count, "no finding");
        Check.Equal(SecondOpinionRun.AgreeExitCode, run.ExitCode, "exit code");
        Check.Equal("alpha", record.ModelA, "model A name");
        Check.Equal("beta", record.ModelB, "model B name");
        Check.Equal(SecondOpinion.PromiseFingerprint(Source(text), function), record.PromiseFingerprint, "fingerprint");
    }

    private static async Task<SecondOpinionRecord> ExpectDiffer(string text, string function, string replyA, string replyB, string input, string pair, CancellationToken cancellationToken)
    {
        (SecondOpinionRunResult run, _, _) = await AskAsync(text, function, [replyA], [replyB], cancellationToken).ConfigureAwait(false);
        SecondOpinionRecord record = Only(run);
        Check.Equal(SecondOpinionRecord.Differ, record.Outcome, "outcome " + Describe(record));
        Check.Contains(input, Inputs(record.Inputs));
        Check.Equal(SecondOpinionRun.FindingExitCode, run.ExitCode, "exit code");
        SpecFinding[] findings = [.. record.Findings.Where(f => f.Message.Contains(pair, StringComparison.Ordinal))];
        Check.True(findings.Length > 0, "a finding names " + pair + ": " + string.Join(" | ", record.Findings.Select(static f => f.Message)));
        Check.True(findings.All(static f => f.Kind == SecondOpinion.FindingKind && f.Suggestion is { Length: > 0 } && f.Inputs.Count > 0), "kind, suggestion and inputs");
        return record;
    }

    [Test]
    private static Task Two_promises_that_agree(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("the same lines", token => ExpectAgree(Exact, "inc", "ensures result == n + 1", "ensures result == n + 1", token)),
                ("different wording of the same promise", token => ExpectAgree(Exact, "inc", "ensures result - 1 == n", "ensures n + 1 == result", token)),
                ("requires lines and two ensures lines in a reply", token => ExpectAgree(
                    Exact, "inc", "requires n < 100\nensures result > n\nensures result <= n + 1", "ensures result == n + 1", token)),
                ("only header, intent and type rules are sent, for functions with an intent line", async token =>
                {
                    var a = new RecordedModelConnection("alpha", "ensures result == q");
                    var b = new RecordedModelConnection("beta", "ensures q == result");
                    string path = Path.Combine(Repo.Root, "tests", "F41-second-opinion", "Samples", "keep.agni");
                    string source = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                    SecondOpinionRunResult run = await SecondOpinionRun.RunFileAsync(Source(source), [a, b], new SpecBudget(), token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal("keep", record.Function, "only the function with an intent line");
                    Check.Equal(SecondOpinionRecord.Agree, record.Outcome, "outcome " + Describe(record));
                    foreach (RecordedModelConnection connection in new[] { a, b })
                    {
                        Check.Equal(1, connection.Requests.Count, "one request each");
                        ModelRequest request = connection.Requests[0];
                        Check.Equal(SecondOpinion.Purpose, request.Purpose, "purpose");
                        Check.Equal(ModelReplies.PromiseLinesShape, request.ReplyShape, "reply shape");
                        string sent = string.Join("\n", request.Texts);
                        Check.Contains(SecondOpinion.HeaderLabel + "fn keep(q: Small) -> Small", sent);
                        Check.Contains(SecondOpinion.IntentLabel + "Gives the same small number back.", sent);
                        Check.Contains(SecondOpinion.TypeRuleLabel + "Small: ", sent);
                        Check.DoesNotContain("return", sent);
                        Check.DoesNotContain("ensures", sent);
                        Check.DoesNotContain("helper", sent);
                    }
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Two_promises_that_differ(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("two exact promises", token => ExpectDiffer(
                    Exact, "inc", "ensures result == n + 1", "ensures result == n + 2", "result = ", "model A (alpha) and model B (beta)", token)),
                ("one promise weaker than the other", token => ExpectDiffer(
                    Exact, "inc", "ensures result == n + 1", "ensures result > n", "result = ", "model A (alpha) and model B (beta)", token)),
                ("an optional result", token => ExpectDiffer(
                    Half, "half", "ensures result == None or n >= 0", "ensures result == None", "result = Some(", "model A (alpha) and model B (beta)", token)),
                ("a choice result", token => ExpectDiffer(
                    Light, "light", "ensures result == Red or result == Green", "ensures result == Green", "result = ", "model A (alpha) and model B (beta)", token)),
                ("two parameters", async token =>
                {
                    SecondOpinionRecord record = await ExpectDiffer(
                        Larger,
                        "larger",
                        "ensures result >= a and result >= b\nensures result == a or result == b",
                        "ensures result >= a and result >= b",
                        "a = ",
                        "model A (alpha) and model B (beta)",
                        token).ConfigureAwait(false);
                    Check.True(record.Comparisons.Any(static c => c.Second == SecondOpinion.FilePromiseLabel && c.Answer == ProbeAnswer.Holds), "model A agrees with the file");
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Reply_that_does_not_compile(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("one retry with the error text, then usable", async token =>
                {
                    (SecondOpinionRunResult run, RecordedModelConnection a, RecordedModelConnection b) = await AskAsync(
                        Exact, "inc", ["ensures result == m + 1", "ensures result == n + 1"], ["ensures result == n + 1"], token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal(SecondOpinionRecord.Agree, record.Outcome, "outcome " + Describe(record));
                    Check.Equal(2, a.Requests.Count, "model A asked twice");
                    Check.Equal(1, b.Requests.Count, "model B asked once");
                    string retry = string.Join("\n", a.Requests[1].Texts);
                    Check.Contains(SecondOpinion.PreviousAnswerLabel + "ensures result == m + 1", retry);
                    Check.Contains(SecondOpinion.ErrorLabel + "AGNI", retry);
                }),
                ("a retry that still does not compile gives a finding", async token =>
                {
                    (SecondOpinionRunResult run, RecordedModelConnection a, _) = await AskAsync(
                        Exact, "inc", ["ensures result == m + 1", "ensures result == k"], ["ensures result == n + 1"], token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal(SecondOpinionRecord.NoUsablePromise, record.Outcome, "outcome " + Describe(record));
                    Check.Equal(2, a.Requests.Count, "only one retry");
                    Check.True(record.Findings.Any(static f => f.Message.Contains("model A (alpha): " + SecondOpinion.NoUsablePromiseMessage, StringComparison.Ordinal) && f.Suggestion is { Length: > 0 }), "finding");
                    Check.True(record.Comparisons.All(static c => c.Second == SecondOpinion.FilePromiseLabel), "only model B is compared, with the file");
                    Check.Equal(SecondOpinionRun.FindingExitCode, run.ExitCode, "exit code");
                }),
                ("a reply of the wrong shape is not retried", async token =>
                {
                    (SecondOpinionRunResult run, RecordedModelConnection a, _) = await AskAsync(
                        Exact, "inc", ["The result is n plus one.", "ensures result == n + 1"], ["ensures result == n + 1"], token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal(SecondOpinionRecord.NoUsablePromise, record.Outcome, "outcome " + Describe(record));
                    Check.Equal(1, a.Requests.Count, "no retry");
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Comparison_with_the_files_promise(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("both models say more than the file", token => ExpectDiffer(
                    Inc("    ensures result > n\n"), "inc", "ensures result == n + 1", "ensures result == n + 1", "result = ", SecondOpinion.FilePromiseLabel, token)),
                ("the file says more than both models", token => ExpectDiffer(
                    Exact, "inc", "ensures result >= n", "ensures n <= result", "result = ", SecondOpinion.FilePromiseLabel, token)),
                ("a file with no ensures line", async token =>
                {
                    (SecondOpinionRunResult run, _, _) = await AskAsync(Inc(string.Empty), "inc", ["ensures result == n + 1"], ["ensures result == n + 1"], token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal(SecondOpinionRecord.NotChecked, record.Outcome, "outcome " + Describe(record));
                    Check.Contains(SpecProbes.NoEnsures, record.Reason);
                    Check.Equal(ProbeAnswer.Holds, record.Comparisons[0].Answer, "the models agree with each other");
                }),
                ("a keeper member function is found", async token =>
                {
                    string keeper = "keeper Stock {\n    var on_hand: Int\n    invariant on_hand >= 0\n\n    "
                        + Note + " Returns how many items remain.\n    fn left() -> Int\n        ensures result >= 0\n    {\n        return on_hand\n    }\n}\n";
                    var a = new RecordedModelConnection("alpha", "ensures result >= 0");
                    var b = new RecordedModelConnection("beta", "ensures result >= 0");
                    SecondOpinionRunResult run = await SecondOpinionRun.RunFileAsync(Source(keeper), [a, b], new SpecBudget(), token).ConfigureAwait(false);
                    SecondOpinionRecord record = Only(run);
                    Check.Equal("Stock.left", record.Function, "keeper function found");
                    Check.Equal(SecondOpinionRecord.NotChecked, record.Outcome, "keeper member not checked by probes yet");
                    Check.Contains(SpecProbes.MemberNotChecked, record.Reason);
                }),
            ],
            cancellationToken);

    [Test]
    private static Task Fewer_than_two_connections(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("no connection", async token =>
                {
                    SecondOpinionRunResult run = await SecondOpinionRun.RunFileAsync(Source(Exact), [], new SpecBudget(), token).ConfigureAwait(false);
                    Check.Equal(SecondOpinionRun.FewerThanTwoConnections, run.Message, "message");
                    Check.Equal(SecondOpinionRun.FewerThanTwoExitCode, run.ExitCode, "exit code");
                    Check.Equal(0, run.Records.Count, "no record");
                }),
                ("one connection is not asked", async token =>
                {
                    var only = new RecordedModelConnection("alpha", "ensures result == n + 1");
                    SecondOpinionRunResult run = await SecondOpinionRun.RunAsync(Source(Exact), "inc", [only], new SpecBudget(), token).ConfigureAwait(false);
                    Check.Equal(SecondOpinionRun.FewerThanTwoConnections, run.Message, "message");
                    Check.Equal(SecondOpinionRun.FewerThanTwoExitCode, run.ExitCode, "exit code");
                    Check.Equal(0, only.Requests.Count, "nothing asked");
                }),
            ],
            cancellationToken);
}
