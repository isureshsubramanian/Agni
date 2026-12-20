using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Agni.Lock;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.SpecQuality;

internal static class ModelConnectionTests
{
    private const string SecretHeader = "pub fn secret_charge(amount: Int) -> Int";

    private const string SecretIntent = "Charges the confidential customer amount.";

    [Test(Smoke = true)]
    private static Task Model_connection_and_reply_checks(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("environment connection recorded connection and failed program", Environment_recorded_and_failed_program_Async),
                ("time limit stops a slow program", Time_limit_stops_a_slow_program_Async),
                ("cancellation stops a running program", Cancellation_stops_a_running_program_Async),
                ("empty reply is reported", Empty_reply_is_reported_Async),
                ("reply longer than 4000 characters is refused", Reply_over_4000_characters_is_refused_Async),
                ("wrong shape is reported and expected shapes pass", Wrong_shape_is_reported_and_expected_shapes_pass_Async),
            ],
            cancellationToken);

    private static async Task Environment_recorded_and_failed_program_Async(CancellationToken cancellationToken)
    {
        Check.Equal(TimeSpan.FromSeconds(120), ProcessModelConnection.DefaultTimeLimit, "default 120-second limit");

        string folder = Repo.NewTempFolder("f32-model-roundtrip");
        try
        {
            string capturedInput = Path.Combine(folder, "stdin.json");
            string echoProgram = await WriteCaptureAndReplyProgramAsync(
                folder,
                "alpha-model",
                capturedInput,
                "Guarantees the returned amount is at least zero.",
                cancellationToken).ConfigureAwait(false);
            string failProgram = await WriteFailingProgramAsync(
                folder,
                "beta-model",
                "leaked stderr mentioning " + SecretHeader,
                7,
                cancellationToken).ConfigureAwait(false);
            string missingProgram = Path.Combine(folder, "no-such-program");

            var env = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [ModelConnections.ModelAVariable] = echoProgram,
                [ModelConnections.ModelBVariable] = failProgram,
            };

            IReadOnlyList<IModelConnection> connections = ModelConnections.FromEnvironment(name => env.GetValueOrDefault(name));
            Check.Equal(2, connections.Count, "two connections from environment");
            Check.Equal("alpha-model", connections[0].Name, "first connection name");
            Check.Equal("beta-model", connections[1].Name, "second connection name");

            var request = new ModelRequest(
                "read-back",
                [SecretHeader, "ensures result >= 0"],
                ModelReplies.SentenceShape);

            ModelCallResult ok = await ModelReplies.AskAsync(connections[0], request, cancellationToken).ConfigureAwait(false);
            Check.True(ok.Ok, "valid model program succeeds: " + string.Join("; ", ok.Problems));
            Check.Equal("Guarantees the returned amount is at least zero.", ok.Reply, "stdout reply");

            string stdinText = await File.ReadAllTextAsync(capturedInput, cancellationToken).ConfigureAwait(false);
            using (JsonDocument doc = JsonDocument.Parse(stdinText))
            {
                JsonElement root = doc.RootElement;
                Check.Equal(JsonValueKind.Object, root.ValueKind, "stdin is one JSON object");
                Check.Equal("read-back", root.GetProperty("purpose").GetString(), "purpose field");
                Check.Equal(ModelReplies.SentenceShape, root.GetProperty("replyShape").GetString(), "replyShape field");
                string[] sentTexts = [.. root.GetProperty("texts").EnumerateArray().Select(static item => item.GetString()!)];
                Check.SameItems([SecretHeader, "ensures result >= 0"], sentTexts, "texts field");
            }

            ModelCallResult stopped = await ModelReplies.AskAsync(connections[1], request, cancellationToken).ConfigureAwait(false);
            Check.True(!stopped.Ok, "stopped program is a problem");
            Check.Equal(string.Empty, stopped.Reply, "failed call gives no reply");
            Check.Contains("exit code 7", stopped.Problems.Single());
            AssertNoLeak(stopped.Problems, SecretHeader, SecretIntent);

            var missing = new ProcessModelConnection("missing-model", missingProgram);
            ModelCallResult notStarted = await ModelReplies.AskAsync(missing, request, cancellationToken).ConfigureAwait(false);
            Check.True(!notStarted.Ok, "missing program is a problem, never a crash");
            Check.Contains("could not start", notStarted.Problems.Single());
            AssertNoLeak(notStarted.Problems, SecretHeader, SecretIntent);

            var recorded = new RecordedModelConnection(
                "stub-a",
                "Guarantees the result is non-negative.",
                "yes: both describe a non-negative result.");
            string firstReply = await recorded.AskAsync(request, cancellationToken).ConfigureAwait(false);
            Check.Equal("Guarantees the result is non-negative.", firstReply, "first recorded reply");
            var secondRequest = new ModelRequest("same-meaning", [firstReply, SecretIntent], ModelReplies.YesNoWhyShape);
            ModelCallResult secondOutcome = await ModelReplies.AskAsync(recorded, secondRequest, cancellationToken).ConfigureAwait(false);
            Check.True(secondOutcome.Ok, "second recorded reply passes shape check");
            Check.Equal(2, recorded.Requests.Count, "recorded connection stores requests");
            Check.Equal("same-meaning", recorded.Requests[1].Purpose, "second recorded request");

            ModelCallResult exhausted = await ModelReplies.AskAsync(recorded, secondRequest, cancellationToken).ConfigureAwait(false);
            Check.True(!exhausted.Ok, "exhausted recorded connection reports a problem");
            AssertNoLeak(exhausted.Problems, SecretHeader, SecretIntent);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Time_limit_stops_a_slow_program_Async(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f32-model-timeout");
        try
        {
            string slowProgram = await WriteSleepingProgramAsync(folder, "slow-model", 10, cancellationToken).ConfigureAwait(false);
            var connection = new ProcessModelConnection("slow-model", slowProgram, TimeSpan.FromMilliseconds(150));
            var request = new ModelRequest("read-back", [SecretHeader, SecretIntent], ModelReplies.SentenceShape);

            var watch = Stopwatch.StartNew();
            ModelCallResult timedOut = await ModelReplies.AskAsync(connection, request, cancellationToken).ConfigureAwait(false);
            watch.Stop();

            Check.True(!timedOut.Ok, "timed-out program is reported as a problem");
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "the hung process was killed promptly");
            Check.Contains("time limit", timedOut.Problems.Single());
            AssertNoLeak(timedOut.Problems, SecretHeader, SecretIntent);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Cancellation_stops_a_running_program_Async(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f32-model-cancel");
        try
        {
            string slowProgram = await WriteSleepingProgramAsync(folder, "cancel-model", 10, cancellationToken).ConfigureAwait(false);
            var connection = new ProcessModelConnection("cancel-model", slowProgram, TimeSpan.FromSeconds(30));
            var request = new ModelRequest("read-back", [SecretHeader], ModelReplies.SentenceShape);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stop.CancelAfter(TimeSpan.FromMilliseconds(120));

            var watch = Stopwatch.StartNew();
            bool cancelled = false;
            try
            {
                await ModelReplies.AskAsync(connection, request, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            watch.Stop();
            Check.True(cancelled, "cancellation throws OperationCanceledException");
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "cancellation stops the process promptly");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Empty_reply_is_reported_Async(CancellationToken cancellationToken)
    {
        string[] shapes = [ModelReplies.SentenceShape, ModelReplies.YesNoWhyShape, ModelReplies.PromiseLinesShape];
        foreach (string shape in shapes)
        {
            IReadOnlyList<string> emptyProblems = ModelReplies.Check(string.Empty, shape);
            Check.Equal(1, emptyProblems.Count, "empty reply count for " + shape);
            Check.Contains("empty", emptyProblems[0]);

            IReadOnlyList<string> blankProblems = ModelReplies.Check("   \r\n\t  ", shape);
            Check.Equal(1, blankProblems.Count, "whitespace reply count for " + shape);
            Check.Contains("empty", blankProblems[0]);
        }

        var recordedEmpty = new RecordedModelConnection("empty-stub", "   ");
        var request = new ModelRequest("read-back", [SecretHeader], ModelReplies.SentenceShape);
        ModelCallResult outcome = await ModelReplies.AskAsync(recordedEmpty, request, cancellationToken).ConfigureAwait(false);
        Check.True(!outcome.Ok, "whitespace recorded reply is rejected");
        Check.Contains("empty", outcome.Problems.Single());
        AssertNoLeak(outcome.Problems, SecretHeader, SecretIntent);
    }

    private static async Task Reply_over_4000_characters_is_refused_Async(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Prefix = "Guarantees ";
        string atLimit = Prefix + new string('a', ModelReplies.MaxReplyLength - Prefix.Length - 1) + ".";
        Check.Equal(4000, atLimit.Length, "exact 4,000-character reply");
        Check.Equal(0, ModelReplies.Check(atLimit, ModelReplies.SentenceShape).Count, "4,000 characters is accepted");

        string secretTail = "secret_tail_marker";
        string overLimit = Prefix + new string('b', ModelReplies.MaxReplyLength - Prefix.Length - secretTail.Length + 1) + secretTail;
        Check.Equal(4001, overLimit.Length, "4,001-character reply");
        IReadOnlyList<string> problems = ModelReplies.Check(overLimit, ModelReplies.SentenceShape);
        Check.Equal(1, problems.Count, "one problem when shape is otherwise valid");
        Check.Contains("4,000", problems[0]);
        AssertNoLeak(problems, secretTail, overLimit);
    }

    private static async Task Wrong_shape_is_reported_and_expected_shapes_pass_Async(CancellationToken cancellationToken)
    {
        await Task.Yield();

        Check.Equal(0, ModelReplies.Check("Guarantees the result is twice n.", ModelReplies.SentenceShape).Count, "valid sentence");
        Check.Equal(0, ModelReplies.Check("Returns a positive balance", ModelReplies.SentenceShape).Count, "valid sentence without a full stop");

        Check.Equal(0, ModelReplies.Check("yes: both say the result is twice n.", ModelReplies.YesNoWhyShape).Count, "valid yes with reason");
        Check.Equal(0, ModelReplies.Check("No, the promise allows any positive value.", ModelReplies.YesNoWhyShape).Count, "valid no with reason");
        Check.True(ModelReplies.TryParseYesNoWhy("Yes - same guarantee.", out bool yesAnswer, out string yesReason), "parsed yes");
        Check.True(yesAnswer, "is yes");
        Check.Equal("same guarantee.", yesReason, "extracted reason");
        Check.True(ModelReplies.TryParseYesNoWhy("no: misses the upper bound", out bool noAnswer, out string noReason), "parsed no");
        Check.True(!noAnswer, "is no");
        Check.Equal("misses the upper bound", noReason, "extracted no reason");

        Check.Equal(0, ModelReplies.Check("requires n >= 0\nensures result == n * 2", ModelReplies.PromiseLinesShape).Count, "valid promise lines");
        Check.Equal(
            0,
            ModelReplies.Check("ensures match item {\n    Some(v) => result == v\n    None => result == 0\n}", ModelReplies.PromiseLinesShape).Count,
            "valid multi-line ensures");

        (string Shape, string BadReply)[] invalidCases =
        [
            (ModelReplies.SentenceShape, "First sentence.\nSecond sentence."),
            (ModelReplies.SentenceShape, "ensures result >= 0"),
            (ModelReplies.SentenceShape, "{\"answer\":\"secret_reply_marker\"}"),
            (ModelReplies.YesNoWhyShape, "yes"),
            (ModelReplies.YesNoWhyShape, "no:"),
            (ModelReplies.YesNoWhyShape, "not the same secret_reply_marker"),
            (ModelReplies.YesNoWhyShape, "maybe: hard to tell"),
            (ModelReplies.PromiseLinesShape, "The function doubles n and mentions secret_reply_marker."),
            (ModelReplies.PromiseLinesShape, "```agni\nensures result >= 0\n```"),
            (ModelReplies.PromiseLinesShape, "ensures"),
            (ModelReplies.PromiseLinesShape, "ensures result >= 0\nExtra prose secret_reply_marker."),
            (ModelReplies.PromiseLinesShape, "fn double(n: Int) -> Int {\n    return n * 2\n}"),
            ("unknown-shape", "Guarantees secret_reply_marker."),
            ("one-sentence", "Guarantees secret_reply_marker."),
        ];

        foreach ((string shape, string badReply) in invalidCases)
        {
            IReadOnlyList<string> problems = ModelReplies.Check(badReply, shape);
            Check.True(problems.Count > 0, $"expected problem for shape '{shape}'");
            AssertNoLeak(problems, "secret_reply_marker");
        }
    }

    private static void AssertNoLeak(IReadOnlyList<string> problems, params string[] forbidden)
    {
        foreach (string problem in problems)
        {
            foreach (string secret in forbidden)
            {
                if (secret.Length > 0)
                {
                    Check.DoesNotContain(secret, problem);
                }
            }
        }
    }

    private static async Task<string> WriteCaptureAndReplyProgramAsync(
        string folder,
        string baseName,
        string capturePath,
        string replyText,
        CancellationToken cancellationToken)
    {
        string replyFile = Path.Combine(folder, baseName + "-reply.txt");
        await File.WriteAllTextAsync(replyFile, replyText + "\n", new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder, baseName + ".cmd");
            string content = "@echo off\r\n"
                + "findstr \"^\" > \"" + capturePath + "\"\r\n"
                + "type \"" + replyFile + "\"\r\n";
            await File.WriteAllTextAsync(script, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            return script;
        }
        else
        {
            string script = Path.Combine(folder, baseName + ".sh");
            string content = "#!/bin/sh\n"
                + "cat > \"" + capturePath + "\"\n"
                + "cat \"" + replyFile + "\"\n";
            await WriteUnixScriptAsync(script, content, cancellationToken).ConfigureAwait(false);
            return script;
        }
    }

    private static async Task<string> WriteFailingProgramAsync(
        string folder,
        string baseName,
        string errorLine,
        int exitCode,
        CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder, baseName + ".cmd");
            string content = "@echo off\r\n"
                + "echo " + errorLine + " 1>&2\r\n"
                + "exit /b " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n";
            await File.WriteAllTextAsync(script, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            return script;
        }
        else
        {
            string script = Path.Combine(folder, baseName + ".sh");
            string content = "#!/bin/sh\n"
                + "echo \"" + errorLine + "\" >&2\n"
                + "exit " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n";
            await WriteUnixScriptAsync(script, content, cancellationToken).ConfigureAwait(false);
            return script;
        }
    }

    private static async Task<string> WriteSleepingProgramAsync(
        string folder,
        string baseName,
        int seconds,
        CancellationToken cancellationToken)
    {
        string count = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder, baseName + ".cmd");
            string content = "@echo off\r\n"
                + "ping -n " + count + " 127.0.0.1 > nul\r\n";
            await File.WriteAllTextAsync(script, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            return script;
        }
        else
        {
            string script = Path.Combine(folder, baseName + ".sh");
            string content = "#!/bin/sh\n"
                + "sleep " + count + "\n";
            await WriteUnixScriptAsync(script, content, cancellationToken).ConfigureAwait(false);
            return script;
        }
    }

    private static async Task WriteUnixScriptAsync(string path, string content, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
