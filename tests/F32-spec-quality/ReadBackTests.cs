using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;

namespace Agni.Tests.SpecQuality;

internal static class ReadBackTests
{
    private const string Intent = "Returns the amount plus one.";

    private static readonly string AddOneSource =
        new string('/', 2) + " " + Intent + "\n"
        + "pub fn add_one(x: Int) -> Int\n"
        + "    requires x >= 0 and x <= 100\n"
        + "    ensures result == x + 1\n"
        + "{\n"
        + "    let secret_step = x + 1\n"
        + "    return secret_step\n"
        + "}\n";

    private static readonly string NoIntentSource =
        "fn helper(x: Int) -> Int\n"
        + "    requires x >= 0 and x <= 100\n"
        + "    ensures result == x\n"
        + "{\n"
        + "    return x\n"
        + "}\n";

    [Test]
    private static Task Read_back_against_recorded_replies(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("same meaning gives no finding and sends only header and promise", Same_meaning_Async),
                ("different meaning gives a read-back finding with both texts", Different_meaning_Async),
                ("malformed replies give a line and no finding", Malformed_reply_Async),
                ("spec prints a read-back failure once", static async rowToken =>
                {
                    using CliKit kit = CliKit.Open("f32-read-back-failure");
                    string path = Path.Combine(kit.Folder, "add.agni");
                    await kit.WriteAsync("add.agni", AddOneSource, rowToken).ConfigureAwait(false);
                    const string status = "read-back not done for add_one:";
                    var connection = new ProcessModelConnection("recorded\n" + status + " recorded", Path.Combine(kit.Folder, "missing-model"));
                    using IDisposable models = SpecModels.UseOnly([connection]);
                    foreach (string[] options in new string[][] { [], ["--json"] })
                    {
                        using var output = new StringWriter();
                        using var error = new StringWriter();
                        int code = await AgniCommandLine.RunAsync(["spec", path, .. options], output, error, rowToken).ConfigureAwait(false);
                        Check.Equal(0, code, "read-back failure does not change the spec verdict");
                        string[] lines = (output.ToString() + "\n" + error.ToString()).Split('\n');
                        Check.Equal(1, lines.Count(static line => line.StartsWith(status, StringComparison.Ordinal)),
                            "one read-back failure");
                        string statusOutput = options.Length == 0 ? output.ToString() : error.ToString();
                        Check.Contains(status + " Model connection 'recorded " + status + " recorded' could not start the program.", statusOutput);
                    }
                }),
                ("function without an intent line is not asked about", No_intent_line_Async),
            ],
            cancellationToken);

    [Test]
    private static async Task No_model_connected_skips_read_back(CancellationToken cancellationToken)
    {
        ReadBackRun library = await ReadBack.RunAllAsync(null, Parse(AddOneSource), Functions(Parse(AddOneSource)), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, library.Findings.Count, "no findings without a connection");
        Check.SameItems([ReadBack.SkippedLine], library.Lines, "skip line");

        using CliKit kit = CliKit.Open("f32-read-back-skipped");
        await kit.WriteAsync("add.agni", AddOneSource, cancellationToken).ConfigureAwait(false);
        ProcessResult text = await kit.AgniAsync(cancellationToken, "spec", "add.agni").ConfigureAwait(false);
        Check.Equal(0, text.ExitCode, "exit unchanged without a model: " + text.Output + text.Error);
        Check.Equal(1, text.Output.Split('\n').Count(static l => l == ReadBack.SkippedLine), "one skip line in " + text.Output);
        Check.DoesNotContain("[read-back]", text.Output);
        Check.Contains("add_one: ok", text.Output);

        ProcessResult json = await kit.AgniAsync(cancellationToken, "spec", "add.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, json.ExitCode, "json exit unchanged without a model: " + json.Error);
        Check.Contains(ReadBack.SkippedLine, json.Error);
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal(0, doc.RootElement.GetProperty("findings").GetArrayLength(), "no json findings");
    }

    private static async Task Same_meaning_Async(CancellationToken cancellationToken)
    {
        SyntaxTree tree = Parse(AddOneSource);
        var connection = new RecordedModelConnection(
            "recorded",
            "Guarantees the result is one more than x when x is between 0 and 100.",
            "yes, both say the result is the input plus one");
        ReadBackRun run = await ReadBack.RunAllAsync(connection, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(1, run.Results.Count, "one function read back");
        Check.Equal(ReadBackAnswer.Same, run.Results[0].Answer, "same answer");
        Check.Equal(0, run.Findings.Count, "no finding");
        Check.Equal(0, run.Lines.Count, "no lines");

        IReadOnlyList<ModelRequest> requests = connection.Requests;
        Check.Equal(2, requests.Count, "two calls");
        Check.Equal(ReadBack.ReadPurpose, requests[0].Purpose, "first purpose");
        Check.Equal(ModelReplies.SentenceShape, requests[0].ReplyShape, "first shape");
        Check.SameItems(
            ["pub fn add_one(x: Int) -> Int", "requires x >= 0 and x <= 100", "ensures result == x + 1"],
            requests[0].Texts,
            "first call texts");
        string firstCall = string.Join("\n", requests[0].Texts);
        Check.DoesNotContain(Intent, firstCall);
        Check.DoesNotContain("secret_step", firstCall);

        Check.Equal(ReadBack.ComparePurpose, requests[1].Purpose, "second purpose");
        Check.Equal(ModelReplies.YesNoWhyShape, requests[1].ReplyShape, "second shape");
        Check.SameItems(
            ["Guarantees the result is one more than x when x is between 0 and 100.", Intent],
            requests[1].Texts,
            "second call texts");
    }

    private static async Task Different_meaning_Async(CancellationToken cancellationToken)
    {
        SyntaxTree tree = Parse(AddOneSource);
        const string reading = "Guarantees the result equals x.";
        var connection = new RecordedModelConnection("recorded", reading, "no: the reading keeps x unchanged but the intent adds one");
        ReadBackRun run = await ReadBack.RunAllAsync(connection, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(ReadBackAnswer.Different, run.Results[0].Answer, "different answer");
        Check.Equal(1, run.Findings.Count, "one finding");
        Agni.SpecQuality.SpecFinding finding = run.Findings[0];
        Check.Equal("read-back", finding.Kind, "kind");
        Check.Equal("add_one", finding.Function, "function");
        Check.Contains(reading, finding.Message);
        Check.Contains(Intent, finding.Message);
        Check.Contains("the reading keeps x unchanged", finding.Message);
        Check.Equal(ReadBack.Advice, finding.Suggestion, "advice");
        Check.Contains("reword the promise or the intent line", finding.Suggestion ?? string.Empty);
        Check.True(finding.Id.StartsWith("add_one-read-back-", StringComparison.Ordinal), "stable id prefix: " + finding.Id);

        var other = new RecordedModelConnection("recorded", "Promises the result is x.", "no, it differs from adding one");
        ReadBackRun again = await ReadBack.RunAllAsync(other, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(finding.Id, again.Findings[0].Id, "id does not depend on the model wording");
    }

    private static async Task Malformed_reply_Async(CancellationToken cancellationToken)
    {
        SyntaxTree tree = Parse(AddOneSource);
        var badReading = new RecordedModelConnection("recorded", "```\nensures result == x\n```");
        ReadBackRun first = await ReadBack.RunAllAsync(badReading, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(ReadBackAnswer.Failed, first.Results[0].Answer, "failed reading");
        Check.Equal(0, first.Findings.Count, "no finding for a malformed reading");
        Check.SameItems(["read-back not done for add_one: the model reply is not one plain sentence"], first.Lines, "reading line");
        Check.Equal(1, badReading.Requests.Count, "second call not made");

        var badAnswer = new RecordedModelConnection("recorded", "Guarantees the result is x plus one.", "maybe");
        ReadBackRun second = await ReadBack.RunAllAsync(badAnswer, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(ReadBackAnswer.Failed, second.Results[0].Answer, "failed answer");
        Check.Equal(0, second.Findings.Count, "no finding for a malformed answer");
        Check.SameItems(["read-back not done for add_one: the model reply is not 'yes' or 'no' with a reason"], second.Lines, "answer line");
    }

    private static async Task No_intent_line_Async(CancellationToken cancellationToken)
    {
        SyntaxTree tree = Parse(NoIntentSource);
        var connection = new RecordedModelConnection("recorded", Array.Empty<string>());
        ReadBackRun run = await ReadBack.RunAllAsync(connection, tree, Functions(tree), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.Results.Count, "no result");
        Check.Equal(0, run.Lines.Count, "no lines");
        Check.Equal(0, connection.Requests.Count, "no model call");
    }

    private static SyntaxTree Parse(string text) => Parser.Parse(new SourceFile("read-back.agni", text));

    private static IEnumerable<(string Name, FunctionSyntax Function)> Functions(SyntaxTree tree) =>
        [.. new FileSyntax(tree.Root).Functions.Select(f => (tree.TextOf(f.Name), f))];
}
