using System.Diagnostics;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.TestRunner;
using static Agni.Tests.Agent.AssistKit;

namespace Agni.Tests.Agent;

internal static class AssistLoopTests
{
    private const string Weaker =
        "fn add(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 1000\n    requires b >= 0 and b <= 1000\n    ensures result >= a\n{\n    return a + b\n}";

    private const string Swapped =
        "fn add(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 1000\n    requires b >= 0 and b <= 1000\n    ensures result == a + b\n{\n    return b + a\n}";

    private const string Wrong =
        "fn add(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 1000\n    requires b >= 0 and b <= 1000\n    ensures result == a + b\n{\n    return a - b\n}";

    [Test]
    private static Task Loop_steps_write_check_fix_verify_done(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("a right first reply is placed, checked, verified and written", First_reply_is_written),
                ("an accepted reply updates the source through a symbolic link", static async rowToken =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        return;
                    }

                    using AssistKit kit = await OpenAsync("linked-source", rowToken).ConfigureAwait(false);
                    string link = Path.Combine(kit.Folder, "link.agni");
                    File.CreateSymbolicLink(link, Path.GetFileName(kit.Path));
                    var model = new RecordedModelConnection("alpha", DoubleFn);
                    AssistResult result = await AssistLoop.RunAsync(link, TaskText, Skill, model, new AssistOptions(), rowToken).ConfigureAwait(false);
                    Check.Equal(AssistStatus.Done, result.Status, Describe(result));
                    Check.Equal(Path.GetFileName(kit.Path), new FileInfo(link).LinkTarget, "link kept");
                    Check.Contains(DoubleFn, await kit.ReadAsync(rowToken).ConfigureAwait(false));
                }),
                ("check errors go back to the model and the fix is written", Check_errors_go_back),
                ("a Broken promise goes back to the model with the verify answer", Broken_goes_back),
                ("an overflow in main goes back to the model with the verify answer", static async rowToken =>
                {
                    const string Safe = "fn main() {\n    let a = 3037000500\n    print(\"{a}\")\n}";
                    const string Overflow = "fn main() {\n    let a = 3037000500\n    print(\"{a * a}\")\n}";
                    using AssistKit kit = await OpenAsync("main-overflow", rowToken, Layout(Safe + "\n")).ConfigureAwait(false);
                    var model = new RecordedModelConnection("alpha", Overflow, Safe);
                    AssistResult result = await kit.RunAsync(model, rowToken).ConfigureAwait(false);
                    Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
                    Check.Equal(2, model.Requests.Count, "the overflow triggers a repair request");
                    Check.Contains("arithmetic check in main", result.Rounds[0].Problems.Single());
                    Check.Contains("broken", result.Rounds[0].VerifyCounts ?? string.Empty);
                    Check.Contains(AssistLoop.VerifyLabel, Sent(model.Requests[1]));
                    await kit.UnchangedAsync(rowToken, Layout(Safe + "\n")).ConfigureAwait(false);

                    using AssistKit existing = await OpenAsync("main-existing-overflow", rowToken, Layout(Overflow + "\n")).ConfigureAwait(false);
                    var addition = new RecordedModelConnection("alpha", DoubleFn);
                    AssistResult accepted = await existing.RunAsync(addition, rowToken).ConfigureAwait(false);
                    Check.Equal(AssistStatus.Done, accepted.Status, "status: " + Describe(accepted));
                    Check.Equal(1, addition.Requests.Count, "the existing overflow does not trigger a repair request");
                    Check.Contains("broken", accepted.Rounds.Single().VerifyCounts ?? string.Empty);
                    Check.Equal(Layout(Overflow + "\n\n" + DoubleFn + "\n"), await existing.ReadAsync(rowToken).ConfigureAwait(false));
                }),
                ("the files the program uses are sent and only the named file changes", Used_files_are_sent),
                ("a repair round may correct a range type added in an earlier round", static async rowToken =>
                {
                    const string Typo = "type Percent = Int where value >= 0 and valu <= 100";
                    const string Fixed = "type Percent = Int where value >= 0 and value <= 100";
                    const string Use = "fn whole(p: Percent) -> Int {\n    return p\n}";
                    using AssistKit kit = await OpenAsync("range-repair", rowToken).ConfigureAwait(false);
                    var model = new RecordedModelConnection("alpha", Typo + "\n\n" + Use, Fixed);
                    AssistResult result = await kit.RunAsync(model, rowToken).ConfigureAwait(false);
                    Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
                    Check.True(result.Rounds[0].CheckErrors > 0, "round 1 has check errors");
                    Check.SameItems(["replaced type Percent"], result.Rounds[1].Changes, "round 2 changes");
                    string written = await kit.ReadAsync(rowToken).ConfigureAwait(false);
                    Check.Contains(Fixed, written);
                    Check.DoesNotContain("valu <=", written);
                }),
            ],
            cancellationToken);

    private static async Task First_reply_is_written(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("first", cancellationToken).ConfigureAwait(false);
        const string Point = "record Point {\n    x: Int\n    y: Int\n}";
        var model = new RecordedModelConnection("alpha", Point + "\n\n" + DoubleFn);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
        Check.Equal(0, result.ExitCode, "exit code");
        Check.True(result.Written, "written");
        Check.Equal(1, model.Requests.Count, "one request");
        ModelRequest request = model.Requests[0];
        Check.Equal(AssistLoop.Purpose, request.Purpose, "purpose");
        Check.Equal(AssistLoop.ReplyShape, request.ReplyShape, "reply shape");
        string sent = Sent(request);
        Check.Contains(AssistLoop.TaskLabel + TaskText, sent);
        Check.Contains(Shop, sent);
        Check.Contains(AssistLoop.KitLabel + Skill, sent);
        Check.Contains("60,000", sent);
        Check.DoesNotContain(AssistLoop.CheckLabel, sent);
        string written = await kit.ReadAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(Layout(Shop + "\n" + Point + "\n\n" + DoubleFn + "\n"), written, "the new record and function are placed at the end in the standard layout");
        AssistRound round = result.Rounds.Single();
        Check.SameItems(["added record Point", "added function larger"], round.Changes, "changes");
        Check.Equal<int?>(0, round.CheckErrors, "check errors");
        Check.Contains("proved", round.VerifyCounts ?? string.Empty);
        Check.Contains("Round 1: added record Point; added function larger. Check: no errors. Verify: ", AssistCommand.RoundLine(round));
        Check.True(!File.Exists(kit.Proposal), "no proposal file");
    }

    private static async Task Check_errors_go_back(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("check-errors", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", DoubleFnWithTypeError, DoubleFn);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
        Check.Equal(2, model.Requests.Count, "two requests");
        Check.True(result.Rounds[0].CheckErrors > 0, "round 1 has check errors");
        Check.Equal<string?>(null, result.Rounds[0].VerifyCounts, "no verify with check errors");
        string second = Sent(model.Requests[1]);
        Check.Contains(AssistLoop.CheckLabel, second);
        Check.Contains("\"command\":\"check\"", second);
        Check.Contains("\"code\":\"AGNI", second);
        Check.Contains("return true", second);
        Check.SameItems(["replaced the body of function larger"], result.Rounds[1].Changes, "round 2 changes");
        Check.Equal(Layout(Shop + "\n" + DoubleFn + "\n"), await kit.ReadAsync(cancellationToken).ConfigureAwait(false), "the fixed file");

        using AssistKit moved = await OpenAsync("changed-on-disk", cancellationToken).ConfigureAwait(false);
        const string ByHand = "fn other() -> Int {\n    return 1\n}\n";
        var meanwhile = new RecordedModelConnection("alpha", async (_, token) =>
        {
            await File.WriteAllTextAsync(moved.Path, ByHand, token).ConfigureAwait(false);
            return DoubleFn;
        });
        AssistResult changed = await moved.RunAsync(meanwhile, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.FileChanged, changed.Status, "status: " + Describe(changed));
        Check.Contains(DiagnosticCodes.AssistFileChanged.Code + ":", changed.Message);
        await moved.UnchangedAsync(cancellationToken, ByHand).ConfigureAwait(false);
        Check.Contains("fn larger", await File.ReadAllTextAsync(moved.Proposal, cancellationToken).ConfigureAwait(false));
    }

    private static async Task Broken_goes_back(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("broken", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", Wrong, Swapped);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
        Check.Equal(2, model.Requests.Count, "two requests");
        Check.Contains("Broken", string.Join(" ", result.Rounds[0].Problems));
        Check.Contains("broken", result.Rounds[0].VerifyCounts ?? string.Empty);
        string second = Sent(model.Requests[1]);
        Check.Contains(AssistLoop.VerifyLabel, second);
        Check.Contains("\"command\":\"verify\"", second);
        Check.Contains("return a - b", second);
        Check.Equal(Layout(Swapped + "\n"), await kit.ReadAsync(cancellationToken).ConfigureAwait(false), "the repaired body");
    }

    private static async Task Used_files_are_sent(CancellationToken cancellationToken)
    {
        string rates = new string('/', 2) + " Gives the rate.\npub fn rate() -> Int {\n    return 5\n}\n";
        string main = Layout("use rates\n\nfn price(n: Int) -> Int {\n    return rates.rate()\n}\n");
        using AssistKit kit = await OpenAsync("modules", cancellationToken, main).ConfigureAwait(false);
        string ratesPath = await kit.WriteAsync("rates.agni", rates, cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha",
            "pub fn rate() -> Int {\n    return 6\n}",
            "fn price(n: Int) -> Int {\n    if n > 0 {\n        return rates.rate()\n    }\n    return 0\n}");
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
        string first = Sent(model.Requests[0]);
        Check.Contains(AssistLoop.FileLabel + "rates.agni", first);
        Check.Contains("return 5", first);
        Problem(result.Rounds[0], DiagnosticCodes.AssistReplyNotPlaced.Code, "'rate' is in rates.agni");
        Check.Contains(AssistLoop.ProblemLabel + DiagnosticCodes.AssistReplyNotPlaced.Code, Sent(model.Requests[1]));
        Check.Equal(rates, await File.ReadAllTextAsync(ratesPath, cancellationToken).ConfigureAwait(false), "the used file is unchanged");
        Check.Contains("return 0", await kit.ReadAsync(cancellationToken).ConfigureAwait(false));
    }

    [Test]
    private static Task Loop_meets_the_approval_lock(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("a weakened approved promise stops the loop and saves the proposal", Lock_refusal_stops),
                ("new promises are written and listed by audit", static async rowToken =>
                {
                    using AssistKit kit = await OpenAsync("assist-review", rowToken).ConfigureAwait(false);
                    string baseline = await kit.ApproveAsync(rowToken).ConfigureAwait(false);
                    const string Reply = "type Percent = Int where value >= 0 and value <= 100\n\n"
                        + "fn one(off: Percent) -> Int\n    ensures result == 1\n{\n    return 1\n}";
                    AssistResult result = await kit.RunAsync(new RecordedModelConnection("alpha", Reply), rowToken).ConfigureAwait(false);
                    Check.Equal(AssistStatus.Done, result.Status, result.Message + " " + string.Join(" | ", result.Reasons.Select(d => d.Message)));
                    Check.True(result.Written, "the reply is written");
                    Check.Contains("ensures result == 1", await kit.ReadAsync(rowToken).ConfigureAwait(false));
                    (Baseline? saved, IReadOnlyList<string> problems) = Baseline.Read(await File.ReadAllTextAsync(baseline, rowToken).ConfigureAwait(false));
                    Check.Equal(0, problems.Count, string.Join(" | ", problems));
                    Check.True(saved is not null && saved.Functions.All(f => f.Name != "one"), "the new function is absent from the approved entries");
                    using var output = new StringWriter();
                    using var error = new StringWriter();
                    int code = await AgniCommandLine.RunAsync(["audit", kit.Path], output, error, rowToken).ConfigureAwait(false);
                    Check.Equal(1, code, "audit exit code: " + error);
                    Check.Contains("one: ensures result == 1 (added by assist, waiting for review)", output.ToString());
                    Check.Contains("Percent: Int where value >= 0 and value <= 100 (added by assist, waiting for review)", output.ToString());
                }),
                ("a harmless change to an approved file carries on and is written", Harmless_change_is_written),
            ],
            cancellationToken);

    private static async Task Lock_refusal_stops(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("lock-refused", cancellationToken).ConfigureAwait(false);
        await kit.ApproveAsync(cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(kit.Proposal, "an older proposal", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", Weaker, Swapped);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.LockRefused, result.Status, "status: " + Describe(result));
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(1, model.Requests.Count, "the loop stops at the refusal and asks nothing more");
        Check.True(!result.Written, "not written");
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(kit.Proposal, result.ProposalPath, "proposal path");
        string proposal = await File.ReadAllTextAsync(kit.Proposal, cancellationToken).ConfigureAwait(false);
        Check.Contains("ensures result >= a", proposal);
        Check.DoesNotContain("an older proposal", proposal);
        Check.Contains(DiagnosticCodes.PromiseChangedSinceApproval.Code, string.Join(",", result.Reasons.Select(static d => d.Code)));
        Check.Contains(DiagnosticCodes.AssistStoppedByLock.Code + ":", result.Message);
        Check.Contains("agni contracts --approve", result.Message);
        Check.Contains("changed promise of add", string.Join("\n", result.LockChanges));
    }

    private static async Task Harmless_change_is_written(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("lock-harmless", cancellationToken).ConfigureAwait(false);
        await kit.ApproveAsync(cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", Swapped);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + result.Message + " " + string.Join(" | ", result.Reasons.Select(static d => d.Code + " " + d.Message)));
        Check.Equal(0, result.Reasons.Count, "no lock reasons");
        Check.Contains("return b + a", await kit.ReadAsync(cancellationToken).ConfigureAwait(false));
        Check.True(!File.Exists(kit.Proposal), "no proposal file");
    }

    [Test]
    private static Task Limits_rounds_reply_size_time_and_cancel(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("rounds", Rounds_limit),
                ("reply size", Reply_size_limit),
                ("time", Time_limit),
                ("cancel", Cancel_stops_cleanly),
            ],
            cancellationToken);

    private static async Task Rounds_limit(CancellationToken cancellationToken)
    {
        Check.Equal(8, AssistOptions.MostRounds, "at most 8 rounds");
        using AssistKit kit = await OpenAsync("rounds", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", static _ => "Here is the code.");
        AssistResult result = await kit.RunAsync(model, cancellationToken, rounds: 2).ConfigureAwait(false);
        Check.Equal(AssistStatus.RoundsUsedUp, result.Status, "status");
        Check.Equal(2, model.Requests.Count, "two rounds asked");
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains(DiagnosticCodes.AssistRoundsUsedUp.Code + ": all 2 rounds", result.Message);
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
        foreach (string[] line in new[] { new[] { "0" }, ["9"], ["two"] })
        {
            (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(["assist", "shop.agni", TaskText, "--rounds", .. line]);
            Check.True(input is null, "--rounds " + line[0] + " is refused");
            Check.Contains("--rounds needs a whole number from 1 to 8", problems.Single());
        }

        (CommandLineInput? three, _) = CommandLineInput.Parse(["assist", "shop.agni", TaskText, "--rounds", "3"]);
        Check.Equal("3", three?.Options[AssistCommand.RoundsOption], "--rounds 3 is accepted");
    }

    private static async Task Reply_size_limit(CancellationToken cancellationToken)
    {
        Check.Equal(60_000, AssistOptions.MostReplyCharacters, "the assist limit");
        Check.Equal(4000, ModelReplies.MaxReplyLength, "the spec and second-opinion limit is unchanged");
        using AssistKit kit = await OpenAsync("size", cancellationToken).ConfigureAwait(false);
        string over = DoubleFn + new string(' ', AssistOptions.MostReplyCharacters + 1 - DoubleFn.Length);
        string at = DoubleFn + new string(' ', AssistOptions.MostReplyCharacters - DoubleFn.Length);
        var model = new RecordedModelConnection("alpha", over, at);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status: " + Describe(result));
        Problem(result.Rounds[0], DiagnosticCodes.AssistReplyTooLong.Code, "the reply exceeds the limit of 60,000 characters, so it was not read.");
        Check.Contains(AssistLoop.ProblemLabel + DiagnosticCodes.AssistReplyTooLong.Code, Sent(model.Requests[1]));
        Check.SameItems(["added function larger"], result.Rounds[1].Changes, "a reply of exactly 60,000 characters is read");
        Check.Contains("Round 1: AGNI3652:", AssistCommand.RoundLine(result.Rounds[0]));
        Check.Contains("Round 2: added function larger.", AssistCommand.RoundLine(result.Rounds[1]));
    }

    private static async Task Time_limit(CancellationToken cancellationToken)
    {
        Check.Equal(TimeSpan.FromSeconds(120), AssistOptions.DefaultTimeLimit, "120 seconds per call");
        using AssistKit kit = await OpenAsync("time", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("slow", static async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            return DoubleFn;
        });
        var watch = Stopwatch.StartNew();
        AssistResult result = await kit.RunAsync(model, cancellationToken, timeLimit: TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
        Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the slow call was stopped");
        Check.Equal(AssistStatus.ModelFailed, result.Status, "status");
        Check.Equal(1, model.Requests.Count, "nothing more was sent");
        Problem(result.Rounds.Single(), DiagnosticCodes.AssistModelFailed.Code, "time limit of 200 ms");
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
        Check.True(!File.Exists(kit.Proposal), "no proposal file");
    }

    private static async Task Cancel_stops_cleanly(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("cancel", cancellationToken).ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var model = new RecordedModelConnection("alpha", async (_, token) =>
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            return DoubleFn;
        });
        bool cancelled = false;
        try
        {
            await kit.RunAsync(model, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Check.True(cancelled, "Ctrl+C stops the loop");
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
        Check.True(!File.Exists(kit.Proposal), "no proposal file");
        using var stopCli = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var cliModel = new RecordedModelConnection("alpha", async (_, token) =>
        {
            await stopCli.CancelAsync().ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            return DoubleFn;
        });
        (int code, _, string error) = await kit.CliAsync(cliModel, stopCli.Token).ConfigureAwait(false);
        Check.Equal(ExitCodes.Cancelled, code, "the command gives 130");
        Check.Contains("Cancelled.", error);
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task Malformed_or_empty_replies(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("an empty reply is a problem for the model and counts a round", Empty_reply),
                ("a reply that is not Agni is a problem for the model", Not_agni_reply),
                ("a reply that names nothing to place, or nothing placeable, is a problem", Nothing_to_place),
            ],
            cancellationToken);

    private static async Task Empty_reply(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("empty", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", " \n\t ", DoubleFn);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status");
        Check.Equal(2, result.Rounds.Count, "the empty reply counts a round");
        Problem(result.Rounds[0], DiagnosticCodes.AssistReplyMalformed.Code, "the reply is empty");
        Check.Contains(AssistLoop.ProblemLabel + DiagnosticCodes.AssistReplyMalformed.Code + ": the reply is empty", Sent(model.Requests[1]));
    }

    private static async Task Not_agni_reply(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("not-agni", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", "Here is the function you asked for.", "```agni\n" + DoubleFn + "\n```", DoubleFn);
        AssistResult result = await kit.RunAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(AssistStatus.Done, result.Status, "status");
        Check.Equal(3, result.Rounds.Count, "rounds");
        Problem(result.Rounds[0], DiagnosticCodes.AssistReplyMalformed.Code, "the reply is not Agni");
        Problem(result.Rounds[1], DiagnosticCodes.AssistReplyMalformed.Code, "no code fences");
        Check.Contains(AssistLoop.ProblemLabel + DiagnosticCodes.AssistReplyMalformed.Code, Sent(model.Requests[2]));
    }

    private static async Task Nothing_to_place(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("nothing", cancellationToken).ConfigureAwait(false);
        string note = new string('/', 2) + " nothing to change";
        var model = new RecordedModelConnection("alpha",
            note,
            "test \"adds\" {\n    assert add(1, 2) == 3\n}",
            "fn add(a: Int, b: Int, c: Int) -> Int {\n    return a + b + c\n}");
        AssistResult result = await kit.RunAsync(model, cancellationToken, rounds: 3).ConfigureAwait(false);
        Check.Equal(AssistStatus.RoundsUsedUp, result.Status, "status");
        Problem(result.Rounds[0], DiagnosticCodes.AssistReplyMalformed.Code, "names nothing to place");
        Problem(result.Rounds[1], DiagnosticCodes.AssistReplyNotPlaced.Code, "a test");
        Problem(result.Rounds[2], DiagnosticCodes.AssistReplyNotPlaced.Code, "changes the first line of function add");
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);
    }
}
