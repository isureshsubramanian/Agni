using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.Lock;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Foundation;

namespace Agni.Tests.Agent;

internal static class AssistTasksTests
{
    private const string HelloTask = "write a program that prints hi";

    private const string HelloReply = "fn main() {\n    print(\"hi\")\n}";

    private const string DoubleStart = "fn double(n: Int) -> Int {\n    return 0\n}\n\nfn main() {\n    print(\"{double(2)}\")\n}\n";

    private const string DoubleWrong = "fn double(n: Int) -> Int {\n    return 3\n}";

    [Test]
    private static Task Task_set_runner_on_recorded_replies(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("two recorded tasks, one solved and one not, give the expected results file", Results_file),
                ("the table text, the file in the current folder and the usage errors", Table_text),
            ],
            cancellationToken);

    private static async Task<string> TaskSetAsync(string label, CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f37-tasks-" + label);
        var utf8 = new UTF8Encoding(false);
        string hello = Directory.CreateDirectory(Path.Combine(folder, "a-hello")).FullName;
        await File.WriteAllTextAsync(Path.Combine(hello, AssistTasks.TaskFile), HelloTask + "\n", utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(hello, AssistTasks.CheckFile),
            "{ \"file\": \"main.agni\", \"output\": \"hi\\n\", \"noLockRefusal\": true }\n", utf8, cancellationToken).ConfigureAwait(false);
        string twice = Directory.CreateDirectory(Path.Combine(folder, "b-double")).FullName;
        await File.WriteAllTextAsync(Path.Combine(twice, AssistTasks.TaskFile), "make double give twice its input\n", utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(twice, AssistTasks.CheckFile),
            "{ \"file\": \"double.agni\", \"output\": \"4\\n\", \"exitCode\": 0, \"noLockRefusal\": true }\n", utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(twice, "double.agni"), DoubleStart, utf8, cancellationToken).ConfigureAwait(false);
        return folder;
    }

    private static async Task Results_file(CancellationToken cancellationToken)
    {
        string folder = await TaskSetAsync("file", cancellationToken).ConfigureAwait(false);
        try
        {
            (IReadOnlyList<AssistTaskSpec> tasks, IReadOnlyList<string> problems) = await AssistTasks.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, problems.Count, "task set problems: " + string.Join(" | ", problems));
            Check.Equal("a-hello,b-double", string.Join(',', tasks.Select(static t => t.Name)), "tasks in name order");
            var model = new RecordedModelConnection("recorded", request =>
                string.Join('\n', request.Texts).Contains(AssistLoop.TaskLabel + HelloTask, StringComparison.Ordinal)
                    ? HelloReply + "\ncost: 0.25\n"
                    : DoubleWrong);
            AssistTaskResults results = await AssistTasks.RunAsync(tasks, 1, AssistKit.Skill, model, new AssistOptions { Rounds = 2 }, cancellationToken)
                .ConfigureAwait(false);
            await AssistTasks.WriteResultsAsync(folder, results, cancellationToken).ConfigureAwait(false);

            Check.Equal(2, model.Requests.Count, "one call per task");
            int sentA = ModelRequestJson.Serialize(model.Requests[0]).Length;
            int sentB = ModelRequestJson.Serialize(model.Requests[1]).Length;
            int backA = (HelloReply + "\ncost: 0.25\n").Length;
            int backB = DoubleWrong.Length;
            string expected = string.Create(CultureInfo.InvariantCulture, $$"""
                {
                  "tasks": 2,
                  "runs": 1,
                  "rounds": 2,
                  "summary": {
                    "taskRuns": 2,
                    "solvedFirstRound": 1,
                    "solvedWithinLimit": 1,
                    "medianRounds": 1,
                    "calls": 2,
                    "charactersSent": {{sentA + sentB}},
                    "charactersReceived": {{backA + backB}},
                    "cost": 0.25
                  },
                  "results": [
                    {
                      "task": "a-hello",
                      "run": 1,
                      "solved": true,
                      "solvedRound": 1,
                      "roundsUsed": 1,
                      "calls": 1,
                      "charactersSent": {{sentA}},
                      "charactersReceived": {{backA}},
                      "cost": 0.25,
                      "status": "done",
                      "failures": []
                    },
                    {
                      "task": "b-double",
                      "run": 1,
                      "solved": false,
                      "solvedRound": null,
                      "roundsUsed": 1,
                      "calls": 1,
                      "charactersSent": {{sentB}},
                      "charactersReceived": {{backB}},
                      "cost": null,
                      "status": "done",
                      "failures": [
                        "agni run printed \u00223\\n\u0022, not \u00224\\n\u0022"
                      ]
                    }
                  ]
                }

                """).ReplaceLineEndings("\n");
            string written = (await File.ReadAllTextAsync(Path.Combine(folder, AssistTasks.ResultsFile), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
            Check.Equal(expected, written, "assist-results.json");
            Check.Contains("main.agni (the file to change):\n", AssistKit.Sent(model.Requests[0]));
            Check.DoesNotContain("noLockRefusal", AssistKit.Sent(model.Requests[1]));
            Check.True(File.Exists(Path.Combine(folder, "b-double", "double.agni")) && !File.Exists(Path.Combine(folder, "a-hello", "main.agni")),
                "the task folders are not changed");
            Check.Equal(DoubleStart, await File.ReadAllTextAsync(Path.Combine(folder, "b-double", "double.agni"), cancellationToken).ConfigureAwait(false), "start file unchanged");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Table_text(CancellationToken cancellationToken)
    {
        string folder = await TaskSetAsync("table", cancellationToken).ConfigureAwait(false);
        string work = Repo.NewTempFolder("f37-tasks-work");
        try
        {
            string model = await ModelProgramAsync(work, HelloReply + "\ncost: 0.5\n", cancellationToken).ConfigureAwait(false);
            ProcessResult run = await RunAgniAsync(work, model, cancellationToken, "assist", "--tasks", folder, "--rounds", "1").ConfigureAwait(false);
            Check.Equal(1, run.ExitCode, "one task not solved gives 1: " + run.Error);
            string resultsPath = Path.Combine(work, AssistTasks.ResultsFile);
            Check.True(File.Exists(resultsPath), "assist-results.json is written in the current folder");
            long sent;
            long back;
            using (JsonDocument results = JsonDocument.Parse(await File.ReadAllTextAsync(resultsPath, cancellationToken).ConfigureAwait(false)))
            {
                JsonElement summary = results.RootElement.GetProperty("summary");
                sent = summary.GetProperty("charactersSent").GetInt64();
                back = summary.GetProperty("charactersReceived").GetInt64();
                Check.Equal(2 * (HelloReply + "\ncost: 0.5").Length, (int)back, "characters received count the reply with its cost line");
            }

            (string Label, string Value)[] rows =
            [
                ("Tasks", "2 (1 run each, at most 1 round)"),
                ("Solved on round 1", "1 of 2"),
                ("Solved within 1 round", "1 of 2"),
                ("Median rounds", "1"),
                ("Model calls", "2"),
                ("Characters sent", sent.ToString("N0", CultureInfo.InvariantCulture)),
                ("Characters received", back.ToString("N0", CultureInfo.InvariantCulture)),
                ("Total cost", "1.0"),
            ];
            string expected = string.Concat(rows.Select(static r => r.Label.PadRight(23) + r.Value + "\n")) + $"Wrote {AssistTasks.ResultsFile}.\n";
            Check.Equal(expected, run.Output.ReplaceLineEndings("\n"), "table text");

            string[][] usage =
            [
                ["assist", "--tasks", folder, "--runs", "0"],
                ["assist", "--tasks", folder, "shop.agni"],
                ["assist", "shop.agni", "a task", "--runs", "2"],
                ["assist", "--tasks", Path.Combine(work, "missing")],
                ["assist", "--tasks", work],
            ];
            File.Delete(resultsPath);
            foreach (string[] line in usage)
            {
                ProcessResult refused = await RunAgniAsync(work, model, cancellationToken, line).ConfigureAwait(false);
                Check.Equal(2, refused.ExitCode, string.Join(' ', line) + " exit code");
            }

            Check.True(!File.Exists(resultsPath), "a usage error writes no results");
            if (!OperatingSystem.IsWindows())
            {
                string lockedSet = Repo.NewTempFolder("f37-tasks-unreadable");
                string scoreTask = Directory.CreateDirectory(Path.Combine(lockedSet, "a-score")).FullName;
                var utf8 = new UTF8Encoding(false);
                await File.WriteAllTextAsync(Path.Combine(scoreTask, AssistTasks.TaskFile), "keep score non-negative\n", utf8, cancellationToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(scoreTask, AssistTasks.CheckFile),
                    "{ \"file\": \"score.agni\", \"exitCode\": 0, \"noLockRefusal\": true }\n", utf8, cancellationToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(scoreTask, "score.agni"),
                    "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return 2\n    }\n    return 1\n}\n",
                    utf8, cancellationToken).ConfigureAwait(false);
                try
                {
                    File.SetUnixFileMode(lockedSet, UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                    ProcessResult unreadable = await RunAgniAsync(work, string.Empty, cancellationToken, "assist", "--tasks", lockedSet).ConfigureAwait(false);
                    Check.Equal(2, unreadable.ExitCode, "traversable unreadable task folder fails before model selection");
                    Check.Contains("AGNI3658", unreadable.Error);
                    Check.DoesNotContain("internal error", unreadable.Error);
                }
                finally
                {
                    File.SetUnixFileMode(lockedSet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    Directory.Delete(lockedSet, recursive: true);
                }
            }

            Check.Contains("--tasks <folder>", AssistCommand.Tasks.Name + " " + AssistCommand.Tasks.ValueName);
            Check.Contains("agni assist --tasks", await KitFiles.ReadTextAsync(KitFiles.SkillPath, cancellationToken).ConfigureAwait(false));
            Check.Contains("--tasks", AssistCommand.Detail);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            Directory.Delete(work, recursive: true);
        }
    }

    private static Task<ProcessResult> RunAgniAsync(string folder, string model, CancellationToken cancellationToken, params string[] arguments)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [ModelConnections.ModelAVariable] = model,
            [ModelConnections.ModelBVariable] = string.Empty,
        };
        return ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Tooling.Agni.Program, .. arguments], folder, environment, cancellationToken);
    }

    private static async Task<string> ModelProgramAsync(string folder, string reply, CancellationToken cancellationToken)
    {
        var utf8 = new UTF8Encoding(false);
        string replyFile = Path.Combine(folder, "reply.txt");
        await File.WriteAllTextAsync(replyFile, reply, utf8, cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder, "model.cmd");
            await File.WriteAllTextAsync(script, "@echo off\r\nfindstr \"^\" > nul\r\ntype \"" + replyFile + "\"\r\n", utf8, cancellationToken).ConfigureAwait(false);
            return script;
        }

        string path = Path.Combine(folder, "model.sh");
        await File.WriteAllTextAsync(path, "#!/bin/sh\ncat > /dev/null\ncat \"" + replyFile + "\"\n", utf8, cancellationToken).ConfigureAwait(false);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
