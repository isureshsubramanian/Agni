using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;

namespace Agni.Cli;

public static class AssistModels
{
    private static readonly AsyncLocal<Choice?> Chosen = new();

    public static IDisposable UseOnly(IModelConnection? connection, TimeSpan? timeLimit = null)
    {
        Choice? previous = Chosen.Value;
        Chosen.Value = new Choice(connection, timeLimit ?? AssistOptions.DefaultTimeLimit);
        return new Restore(previous);
    }

    internal static (IModelConnection? Connection, TimeSpan TimeLimit) Current() =>
        Chosen.Value is { } chosen
            ? (chosen.Connection, chosen.TimeLimit)
            : (ModelConnections.FromEnvironmentVariable(ModelConnections.ModelAVariable, null, AssistOptions.DefaultTimeLimit), AssistOptions.DefaultTimeLimit);

    private sealed record Choice(IModelConnection? Connection, TimeSpan TimeLimit);

    private sealed class Restore(Choice? previous) : IDisposable
    {
        public void Dispose() => Chosen.Value = previous;
    }
}

public static class KitLocation
{
    public static string? FindSkill(string start)
    {
        ArgumentNullException.ThrowIfNull(start);
        for (string? directory = Path.GetFullPath(start); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "skills", "agni", "SKILL.md");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

public static class AssistCommand
{
    public const string RoundsOption = "--rounds";

    public static OptionInfo Rounds { get; } = new(RoundsOption, "<n>", "use at most n rounds, from 1 to 8 (default 8)");

    public const string TasksOption = "--tasks";

    public const string RunsOption = "--runs";

    public static OptionInfo Tasks { get; } = new(TasksOption, "<folder>", "run every task of a task set and write assist-results.json in the current folder");

    public static OptionInfo Runs { get; } = new(RunsOption, "<n>", "with --tasks, run each task n times, from 1 to 100 (default 1)");

    public static bool TryParseRuns(string? text, out int runs) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out runs) && runs >= 1 && runs <= AssistTasks.MostRuns;

    public static string RunsProblem(string value) =>
        $"--runs needs a whole number from 1 to 100, for example --runs 3, but '{value}' was given.";

    public const string Detail =
        "Asks the AI model named by AGNI_MODEL_A to do the task in the file, then checks its reply the way agni check and agni verify do and sends any problems back, "
        + "for at most 8 rounds (--rounds n lowers it). The model gets the file, the files it uses, the task, the kit's SKILL.md and, from round 2, the last check and verify answers; "
        + "it replies with whole functions, lemmas, records and new type declarations with where rules, placed the way agni edit places them. The file is written only when check finds no errors, verify finds nothing Broken that was not Broken before "
        + "and the approval lock refuses nothing. When the lock refuses, the file is not changed and the proposal is saved beside it as file.agni.assist; a person approves with agni contracts --approve. An old file.agni.assist that agni assist wrote is removed when a run starts; any other file there stops the run (exit 2) so it is not overwritten. "
        + "A reply may have at most 60,000 characters; each model call may take at most 120 seconds. Exits 0 when the file was written or was already right, 1 when assist stopped without success, "
        + "2 for a usage error (also when AGNI_MODEL_A is not set; nothing is sent then). "
        + "agni assist --tasks <folder> [--runs n] measures the model on a task set: each folder inside holds task.txt (the task), check.json (what success means: "
        + "file, the .agni file to change, which starts empty when the folder has none; output and exitCode of agni run; verdicts of agni verify for named promises; noLockRefusal, always true) "
        + "and the starting files. Every task runs n times (default 1) in a temporary copy through the same loop, and assist-results.json in the current folder records "
        + "for each task and run whether it was solved, on which round, the rounds used, the model calls, the characters sent and received and the cost. "
        + "A reply whose last line is cost: <number> gives the cost of that call; the line is removed before the reply is read. "
        + "A short table follows. Exits 0 when every run was solved, 1 when one was not, 2 for a usage error.";

    public static bool TryParseRounds(string? text, out int rounds) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out rounds) && rounds >= 1 && rounds <= AssistOptions.MostRounds;

    public static string RoundsProblem(string value) =>
        $"--rounds needs a whole number from 1 to 8, for example --rounds 3, but '{value}' was given.";

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Options.ContainsKey(TasksOption))
        {
            return await RunTasksAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        var problems = new List<string>();
        if (input.Options.ContainsKey(RunsOption))
        {
            problems.Add("--runs works only together with --tasks.");
        }

        if (input.Operands.Count == 0)
        {
            problems.Add("'agni assist' needs an .agni file and a task in quotes, as in 'agni assist shop.agni \"add a discount function\"'.");
            return await AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        problems.AddRange(SingleFileCommands.CheckOperands("assist", [input.Operands[0]]));
        if (input.Operands.Count < 2 || string.IsNullOrWhiteSpace(input.Operands[1]))
        {
            problems.Add($"'agni assist' needs a task in quotes after the file, as in 'agni assist {input.Operands[0]} \"add a discount function\"'.");
        }
        else if (input.Operands.Count > 2)
        {
            string extra = string.Join(' ', input.Operands.Skip(2).Select(static w => $"'{w}'"));
            problems.Add($"'agni assist' takes one .agni file and one task, but {extra} came after the task. Put the whole task in quotes.");
        }

        int rounds = AssistOptions.MostRounds;
        if (input.Options.TryGetValue(RoundsOption, out string? roundsText) && !TryParseRounds(roundsText, out rounds))
        {
            problems.Add(RoundsProblem(roundsText ?? string.Empty));
        }

        if (problems.Count > 0)
        {
            return await AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (IModelConnection? connection, TimeSpan timeLimit) = AssistModels.Current();
        if (connection is null)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistNeedsModel.Code}: agni assist needs a model connection: set {ModelConnections.ModelAVariable} to the program that answers. Nothing was sent."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? skillPath = KitLocation.FindSkill(AppContext.BaseDirectory);
        if (skillPath is null)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistKitMissing.Code}: the Agni kit (skills/agni/SKILL.md) was not found next to agni or in a folder above it. Nothing was sent."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string path = input.Operands[0];
        string skill;
        try
        {
            skill = (await File.ReadAllTextAsync(skillPath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistKitMissing.Code}: the Agni kit (skills/agni/SKILL.md) could not be read: {exception.Message}"],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            _ = new SingleFileCommands.SourceInput(path, await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistFileChanged.Code}: The file '{ShownPaths.Slashes(path)}' could not be read: {exception.Message}"],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistFileChanged.Code}: The input file is not valid UTF-8."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (await AssistLoop.RemoveOldProposalAsync(path, cancellationToken).ConfigureAwait(false) is { } kept)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [kept],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        var options = new AssistOptions { Rounds = rounds, TimeLimit = timeLimit };
        AssistResult result = await AssistLoop.RunAsync(path, input.Operands[1], skill, connection, options, cancellationToken).ConfigureAwait(false);
        if (input.Json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "assist", path, result.StatusWord, result.ExitCode, result.Reasons, [], w => WriteJson(w, result), cancellationToken)
                .ConfigureAwait(false);
            return result.ExitCode;
        }

        foreach (AssistRound round in result.Rounds)
        {
            await output.WriteLineAsync(RoundLine(round).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        if (result.Reasons.Count > 0)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, result.Reasons, [], cancellationToken).ConfigureAwait(false);
            foreach (string change in result.LockChanges)
            {
                await error.WriteLineAsync(("  " + change).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        await (result.ExitCode == ExitCodes.Success ? output : error).WriteLineAsync(result.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
        return result.ExitCode;
    }

    private static async Task<int> RunTasksAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string folder = input.Options[TasksOption] ?? string.Empty;
        var problems = new List<string>();
        if (input.Operands.Count > 0)
        {
            string extra = string.Join(' ', input.Operands.Select(static w => $"'{w}'"));
            problems.Add($"'agni assist --tasks' takes a task folder and no file or task, but {extra} was given.");
        }

        int rounds = AssistOptions.MostRounds;
        if (input.Options.TryGetValue(RoundsOption, out string? roundsText) && !TryParseRounds(roundsText, out rounds))
        {
            problems.Add(RoundsProblem(roundsText ?? string.Empty));
        }

        int runs = 1;
        if (input.Options.TryGetValue(RunsOption, out string? runsText) && !TryParseRuns(runsText, out runs))
        {
            problems.Add(RunsProblem(runsText ?? string.Empty));
        }

        if (problems.Count > 0)
        {
            return await AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (IReadOnlyList<AssistTaskSpec> tasks, IReadOnlyList<string> taskProblems) = await AssistTasks.ReadAsync(folder, cancellationToken).ConfigureAwait(false);
        if (taskProblems.Count > 0)
        {
            return await AgniCommandLine.ReportUsageAsync([.. taskProblems, "Nothing was sent."], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (IModelConnection? connection, TimeSpan timeLimit) = AssistModels.Current();
        if (connection is null)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistNeedsModel.Code}: agni assist needs a model connection: set {ModelConnections.ModelAVariable} to the program that answers. Nothing was sent."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? skillPath = KitLocation.FindSkill(AppContext.BaseDirectory);
        if (skillPath is null)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistKitMissing.Code}: the Agni kit (skills/agni/SKILL.md) was not found next to agni or in a folder above it. Nothing was sent."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string skill;
        try
        {
            skill = (await File.ReadAllTextAsync(skillPath, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistKitMissing.Code}: the Agni kit (skills/agni/SKILL.md) could not be read: {exception.Message}"],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        var options = new AssistOptions { Rounds = rounds, TimeLimit = timeLimit };
        AssistTaskResults results = await AssistTasks.RunAsync(tasks, runs, skill, connection, options, cancellationToken).ConfigureAwait(false);
        try
        {
            await AssistTasks.WriteResultsAsync(Directory.GetCurrentDirectory(), results, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"{DiagnosticCodes.AssistFileChanged.Code}: {AssistTasks.ResultsFile} could not be written: {exception.Message}"],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }
        int code = results.AllSolved ? ExitCodes.Success : ExitCodes.Failures;
        if (input.Json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "assist", folder, "measured", code, [], [], w => AssistTasks.WriteJson(w, results), cancellationToken)
                .ConfigureAwait(false);
            return code;
        }

        await output.WriteAsync(AssistTasks.Table(results).AsMemory(), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"Wrote {AssistTasks.ResultsFile}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return code;
    }

    public static string RoundLine(AssistRound round)
    {
        ArgumentNullException.ThrowIfNull(round);
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"Round {round.Number}: ");
        if (round.Changes.Count == 0 && round.Problems.Count > 0 && round.CheckErrors is null && round.VerifyCounts is null)
        {
            line.AppendJoin(' ', round.Problems);
            return line.ToString();
        }

        line.Append(round.Changes.Count == 0 ? "no change placed" : string.Join("; ", round.Changes));
        line.Append('.');
        if (round.CheckErrors is int errors)
        {
            line.Append(errors switch
            {
                0 => " Check: no errors.",
                1 => " Check: 1 error.",
                _ => string.Create(CultureInfo.InvariantCulture, $" Check: {errors} errors."),
            });
        }

        if (round.VerifyCounts is { } counts)
        {
            line.Append(" Verify: ").Append(counts.TrimEnd());
            if (line[^1] != '.')
            {
                line.Append('.');
            }
        }

        foreach (string problem in round.Problems)
        {
            line.Append(' ').Append(problem);
        }

        return line.ToString();
    }

    private static void WriteJson(Utf8JsonWriter writer, AssistResult result)
    {
        writer.WriteBoolean("written", result.Written);
        writer.WriteString("message", result.Message);
        if (result.ProposalPath is { } proposal)
        {
            writer.WriteString("proposal", proposal);
        }
        else
        {
            writer.WriteNull("proposal");
        }

        writer.WriteStartArray("rounds");
        foreach (AssistRound round in result.Rounds)
        {
            writer.WriteStartObject();
            writer.WriteNumber("round", round.Number);
            writer.WriteString("line", RoundLine(round));
            writer.WriteStartArray("changes");
            foreach (string change in round.Changes)
            {
                writer.WriteStringValue(change);
            }

            writer.WriteEndArray();
            if (round.CheckErrors is int errors)
            {
                writer.WriteNumber("checkErrors", errors);
            }
            else
            {
                writer.WriteNull("checkErrors");
            }

            if (round.VerifyCounts is { } counts)
            {
                writer.WriteString("verify", counts);
            }
            else
            {
                writer.WriteNull("verify");
            }

            writer.WriteStartArray("problems");
            foreach (string problem in round.Problems)
            {
                writer.WriteStringValue(problem);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("lockChanges");
        foreach (string change in result.LockChanges)
        {
            writer.WriteStringValue(change);
        }

        writer.WriteEndArray();
    }
}
