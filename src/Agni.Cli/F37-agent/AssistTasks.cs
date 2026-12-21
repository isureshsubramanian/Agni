using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;

namespace Agni.Cli;

public sealed record ExpectedVerdict(string Function, string? Promise, string Verdict);

public sealed record AssistTaskCheck(string File, string? Output, int? ExitCode, IReadOnlyList<ExpectedVerdict> Verdicts);

public sealed record AssistTaskSpec(string Name, string Folder, string Task, AssistTaskCheck Check);

public sealed record AssistTaskRun(
    string Task,
    int Run,
    bool Solved,
    int? SolvedRound,
    int RoundsUsed,
    int Calls,
    long CharactersSent,
    long CharactersReceived,
    decimal? Cost,
    string Status,
    IReadOnlyList<string> Failures);

public sealed record AssistTaskResults(int Tasks, int RunsPerTask, int Rounds, IReadOnlyList<AssistTaskRun> Runs)
{
    public int TaskRuns => Runs.Count;

    public int SolvedFirstRound => Runs.Count(static r => r.Solved && r.SolvedRound == 1);

    public int SolvedWithinLimit => Runs.Count(static r => r.Solved);

    public double MedianRounds
    {
        get
        {
            int[] rounds = [.. Runs.Select(static r => r.RoundsUsed).Order()];
            if (rounds.Length == 0)
            {
                return 0;
            }

            int middle = rounds.Length / 2;
            return rounds.Length % 2 == 1 ? rounds[middle] : (rounds[middle - 1] + rounds[middle]) / 2.0;
        }
    }

    public int Calls => Runs.Sum(static r => r.Calls);

    public long CharactersSent => Runs.Sum(static r => r.CharactersSent);

    public long CharactersReceived => Runs.Sum(static r => r.CharactersReceived);

    public decimal? Cost => Runs.Any(static r => r.Cost is not null) ? Runs.Sum(static r => r.Cost ?? 0m) : null;

    public bool AllSolved => Runs.All(static r => r.Solved);
}

public sealed class MeasuredConnection(IModelConnection inner) : IModelConnection
{
    public const string CostLabel = "cost:";

    private readonly System.Threading.Lock _gate = new();

    public string Name => inner.Name;

    public int Calls { get; private set; }

    public long CharactersSent { get; private set; }

    public long CharactersReceived { get; private set; }

    public decimal? Cost { get; private set; }

    public async Task<string> AskAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        int sent = ModelRequestJson.Serialize(request).Length;
        lock (_gate)
        {
            Calls++;
            CharactersSent += sent;
        }

        string reply = await inner.AskAsync(request, cancellationToken).ConfigureAwait(false) ?? string.Empty;
        (string text, decimal? cost) = SplitCost(reply);
        lock (_gate)
        {
            CharactersReceived += reply.Length;
            if (cost is decimal given)
            {
                Cost = (Cost ?? 0m) + given;
            }
        }

        return text;
    }

    public static (string Reply, decimal? Cost) SplitCost(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string trimmed = reply.ReplaceLineEndings("\n").TrimEnd('\n', ' ', '\t');
        int lineStart = trimmed.LastIndexOf('\n') + 1;
        string last = trimmed[lineStart..].Trim();
        if (!last.StartsWith(CostLabel, StringComparison.Ordinal))
        {
            return (reply, null);
        }

        string number = last[CostLabel.Length..].Trim();
        if (number.Length == 0
            || !decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal cost))
        {
            return (reply, null);
        }

        return (trimmed[..lineStart].TrimEnd('\n'), cost);
    }
}

public static class AssistTasks
{
    public const string TaskFile = "task.txt";

    public const string CheckFile = "check.json";

    public const string ResultsFile = "assist-results.json";

    public const int MostRuns = 100;

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly string[] VerdictWords =
        [VerifyCommand.ProvedWord, VerifyCommand.BrokenWord, VerifyCommand.NotSureWord, VerifyCommand.BoundedWord, VerifyCommand.NoCallerWord];

    public static async Task<(IReadOnlyList<AssistTaskSpec> Tasks, IReadOnlyList<string> Problems)> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var problems = new List<string>();
        var tasks = new List<AssistTaskSpec>();
        if (!Directory.Exists(folder))
        {
            problems.Add($"{DiagnosticCodes.AssistFileChanged.Code}: The task folder '{ShownPaths.Slashes(folder)}' was not found.");
            return (tasks, problems);
        }

        string[] folders;
        try
        {
            folders = [.. Directory.GetDirectories(folder).Order(StringComparer.Ordinal)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{DiagnosticCodes.AssistFileChanged.Code}: The task folder '{ShownPaths.Slashes(folder)}' could not be read: {exception.Message}");
            return (tasks, problems);
        }

        if (folders.Length == 0)
        {
            problems.Add($"{DiagnosticCodes.AssistFileChanged.Code}: The task folder '{ShownPaths.Slashes(folder)}' holds no task folders; each task is a folder with {TaskFile} and {CheckFile}.");
            return (tasks, problems);
        }

        foreach (string taskFolder in folders)
        {
            string name = Path.GetFileName(taskFolder);
            string taskPath = Path.Combine(taskFolder, TaskFile);
            string checkPath = Path.Combine(taskFolder, CheckFile);
            if (!File.Exists(taskPath) || !File.Exists(checkPath))
            {
                problems.Add($"{DiagnosticCodes.AssistFileChanged.Code}: The task '{name}' needs both {TaskFile} and {CheckFile}.");
                continue;
            }

            string task;
            string checkText;
            try
            {
                task = (await File.ReadAllTextAsync(taskPath, Utf8NoMark, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n").Trim();
                checkText = await File.ReadAllTextAsync(checkPath, Utf8NoMark, cancellationToken).ConfigureAwait(false);
                foreach (string startingFile in Directory.GetFiles(taskFolder))
                {
                    using FileStream readable = File.OpenRead(startingFile);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                problems.Add($"{DiagnosticCodes.AssistFileChanged.Code}: The task '{name}' could not be read: {exception.Message}");
                continue;
            }

            if (task.Length == 0)
            {
                problems.Add($"The task '{name}' has an empty {TaskFile}.");
                continue;
            }

            (AssistTaskCheck? check, string? problem) = ParseCheck(checkText);
            if (check is null)
            {
                problems.Add($"The task '{name}' has a {CheckFile} that cannot be used: {problem}");
                continue;
            }

            tasks.Add(new AssistTaskSpec(name, taskFolder, task, check));
        }

        return (tasks, problems);
    }

    public static (AssistTaskCheck? Check, string? Problem) ParseCheck(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException exception)
        {
            return (null, "it is not JSON (" + exception.Message + ").");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "it must be one JSON object.");
            }

            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Name is not ("file" or "output" or "exitCode" or "verdicts" or "noLockRefusal"))
                {
                    return (null, $"'{property.Name}' is not a known field; the fields are file, output, exitCode, verdicts and noLockRefusal.");
                }
            }

            if (!root.TryGetProperty("file", out JsonElement fileElement) || fileElement.ValueKind != JsonValueKind.String
                || fileElement.GetString() is not { } file || !ValidFileName(file))
            {
                return (null, "'file' must name the .agni file to change, a plain file name such as main.agni.");
            }

            if (!root.TryGetProperty("noLockRefusal", out JsonElement lockElement) || lockElement.ValueKind != JsonValueKind.True)
            {
                return (null, "'noLockRefusal' must be true: a task is solved only when the approval lock refused nothing.");
            }

            string? output = null;
            if (root.TryGetProperty("output", out JsonElement outputElement))
            {
                if (outputElement.ValueKind != JsonValueKind.String)
                {
                    return (null, "'output' must be the text the program prints.");
                }

                output = outputElement.GetString()!.ReplaceLineEndings("\n");
            }

            int? exitCode = null;
            if (root.TryGetProperty("exitCode", out JsonElement exitElement))
            {
                if (exitElement.ValueKind != JsonValueKind.Number || !exitElement.TryGetInt32(out int code) || code is < 0 or > 255)
                {
                    return (null, "'exitCode' must be a whole number from 0 to 255.");
                }

                exitCode = code;
            }

            var verdicts = new List<ExpectedVerdict>();
            if (root.TryGetProperty("verdicts", out JsonElement verdictsElement))
            {
                if (verdictsElement.ValueKind != JsonValueKind.Array)
                {
                    return (null, "'verdicts' must be a list of objects with function, verdict and, if wanted, promise.");
                }

                foreach (JsonElement item in verdictsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("function", out JsonElement function) || function.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(function.GetString())
                        || !item.TryGetProperty("verdict", out JsonElement verdict) || verdict.ValueKind != JsonValueKind.String
                        || !VerdictWords.Contains(verdict.GetString(), StringComparer.Ordinal)
                        || item.EnumerateObject().Any(static p => p.Name is not ("function" or "promise" or "verdict")))
                    {
                        return (null, "each verdict needs a function and a verdict word (" + string.Join(", ", VerdictWords) + "), and may name a promise by its text.");
                    }

                    string? promise = null;
                    if (item.TryGetProperty("promise", out JsonElement promiseElement))
                    {
                        if (promiseElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(promiseElement.GetString()))
                        {
                            return (null, "a verdict's 'promise' must be the promise text as agni verify shows it.");
                        }

                        promise = promiseElement.GetString();
                    }

                    verdicts.Add(new ExpectedVerdict(function.GetString()!, promise, verdict.GetString()!));
                }
            }

            if (output is null && exitCode is null && verdicts.Count == 0)
            {
                return (null, "it must say what success means: output, exitCode or verdicts.");
            }

            if (output is not null && exitCode is null)
            {
                exitCode = 0;
            }

            return (new AssistTaskCheck(file, output, exitCode, verdicts), null);
        }
    }

    private static bool ValidFileName(string file) =>
        file.EndsWith(".agni", StringComparison.Ordinal) && file.Length > ".agni".Length
        && file.IndexOfAny(['/', '\\', ':']) < 0 && file != "." && file != "..";

    public static async Task<AssistTaskResults> RunAsync(
        IReadOnlyList<AssistTaskSpec> tasks,
        int runs,
        string skill,
        IModelConnection connection,
        AssistOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        if (runs is < 1 or > MostRuns)
        {
            throw new ArgumentOutOfRangeException(nameof(runs), "A task set runs 1 to 100 times.");
        }

        var results = new List<AssistTaskRun>();
        foreach (AssistTaskSpec task in tasks)
        {
            for (int run = 1; run <= runs; run++)
            {
                results.Add(await RunOneAsync(task, run, skill, connection, options, cancellationToken).ConfigureAwait(false));
            }
        }

        return new AssistTaskResults(tasks.Count, runs, options.Rounds, results);
    }

    private static async Task<AssistTaskRun> RunOneAsync(
        AssistTaskSpec task, int run, string skill, IModelConnection connection, AssistOptions options, CancellationToken cancellationToken)
    {
        string root = Path.Combine(Path.GetTempPath(), "agni-assist-tasks", Guid.NewGuid().ToString("N"));
        string copy = Path.Combine(root, task.Name);
        try
        {
            Directory.CreateDirectory(copy);
            foreach (string file in Directory.GetFiles(task.Folder))
            {
                string name = Path.GetFileName(file);
                if (name is TaskFile or CheckFile)
                {
                    continue;
                }

                File.Copy(file, Path.Combine(copy, name));
            }

            string path = Path.Combine(copy, task.Check.File);
            if (!File.Exists(path))
            {
                await File.WriteAllTextAsync(path, string.Empty, Utf8NoMark, cancellationToken).ConfigureAwait(false);
            }

            var measured = new MeasuredConnection(connection);
            AssistResult result = await AssistLoop.RunAsync(path, task.Task, skill, measured, options, cancellationToken).ConfigureAwait(false);
            var failures = new List<string>();
            if (result.Status == AssistStatus.LockRefused)
            {
                failures.Add("the approval lock refused the proposal");
            }
            else if (result.Status != AssistStatus.Done)
            {
                failures.Add(result.Message.Replace(path, task.Check.File, StringComparison.Ordinal));
                if (result.Rounds.Count > 0)
                {
                    failures.AddRange(result.Rounds[^1].Problems.Select(p => p.Replace(path, task.Check.File, StringComparison.Ordinal)));
                }
            }
            else
            {
                failures.AddRange(await CheckAsync(path, task.Check, cancellationToken).ConfigureAwait(false));
            }

            bool solved = failures.Count == 0;
            return new AssistTaskRun(task.Name, run, solved, solved ? result.Rounds.Count : null, result.Rounds.Count,
                measured.Calls, measured.CharactersSent, measured.CharactersReceived, measured.Cost, result.StatusWord, failures);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<List<string>> CheckAsync(string path, AssistTaskCheck check, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        if (check.Output is not null || check.ExitCode is not null)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            int code = await AgniCommandLine.RunAsync(["run", path], output, error, cancellationToken).ConfigureAwait(false);
            string printed = output.ToString().ReplaceLineEndings("\n");
            if (check.ExitCode is int expectedCode && code != expectedCode)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"agni run gave exit code {code}, not {expectedCode}"));
            }

            if (check.Output is { } expected && !string.Equals(printed, expected, StringComparison.Ordinal))
            {
                failures.Add($"agni run printed {JsonSerializer.Serialize(printed)}, not {JsonSerializer.Serialize(expected)}");
            }
        }

        if (check.Verdicts.Count > 0)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            _ = await AgniCommandLine.RunAsync(["verify", path, "--json"], output, error, cancellationToken).ConfigureAwait(false);
            var found = new List<(string Function, string Text, string Verdict)>();
            try
            {
                using JsonDocument document = JsonDocument.Parse(output.ToString());
                if (document.RootElement.TryGetProperty("promises", out JsonElement promises) && promises.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement promise in promises.EnumerateArray())
                    {
                        found.Add((promise.GetProperty("function").GetString() ?? string.Empty,
                            promise.GetProperty("text").GetString() ?? string.Empty,
                            promise.GetProperty("verdict").GetString() ?? string.Empty));
                    }
                }
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                failures.Add("agni verify --json gave no readable answer");
                return failures;
            }

            foreach (ExpectedVerdict expected in check.Verdicts)
            {
                var matching = found.Where(f => string.Equals(f.Function, expected.Function, StringComparison.Ordinal)
                    && (expected.Promise is null || string.Equals(f.Text, expected.Promise, StringComparison.Ordinal))).ToList();
                string what = expected.Promise is null ? $"promise of {expected.Function}" : $"promise of {expected.Function} '{expected.Promise}'";
                if (matching.Count == 0)
                {
                    failures.Add($"agni verify shows no {what}");
                }
                else if (matching.FirstOrDefault(m => !string.Equals(m.Verdict, expected.Verdict, StringComparison.Ordinal)) is { Verdict.Length: > 0 } other)
                {
                    failures.Add($"agni verify gives the {what} the verdict {other.Verdict}, not {expected.Verdict}");
                }
            }
        }

        return failures;
    }

    public static string Table(AssistTaskResults results)
    {
        ArgumentNullException.ThrowIfNull(results);
        string runs = results.RunsPerTask == 1 ? "1 run" : Number(results.RunsPerTask) + " runs";
        string rounds = results.Rounds == 1 ? "1 round" : Number(results.Rounds) + " rounds";
        string of = " of " + Number(results.TaskRuns);
        (string Label, string Value)[] rows =
        [
            ("Tasks", $"{Number(results.Tasks)} ({runs} each, at most {rounds})"),
            ("Solved on round 1", Number(results.SolvedFirstRound) + of),
            ($"Solved within {rounds}", Number(results.SolvedWithinLimit) + of),
            ("Median rounds", results.MedianRounds.ToString("0.#", CultureInfo.InvariantCulture)),
            ("Model calls", Number(results.Calls)),
            ("Characters sent", results.CharactersSent.ToString("N0", CultureInfo.InvariantCulture)),
            ("Characters received", results.CharactersReceived.ToString("N0", CultureInfo.InvariantCulture)),
            ("Total cost", results.Cost is decimal cost ? cost.ToString(CultureInfo.InvariantCulture) : "none given"),
        ];
        int width = rows.Max(static r => r.Label.Length) + 2;
        var text = new StringBuilder();
        foreach ((string label, string value) in rows)
        {
            text.Append(label.PadRight(width)).Append(value).Append('\n');
        }

        return text.ToString();
    }

    private static string Number(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static void WriteJson(Utf8JsonWriter writer, AssistTaskResults results)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(results);
        writer.WriteNumber("tasks", results.Tasks);
        writer.WriteNumber("runs", results.RunsPerTask);
        writer.WriteNumber("rounds", results.Rounds);
        writer.WriteStartObject("summary");
        writer.WriteNumber("taskRuns", results.TaskRuns);
        writer.WriteNumber("solvedFirstRound", results.SolvedFirstRound);
        writer.WriteNumber("solvedWithinLimit", results.SolvedWithinLimit);
        writer.WriteNumber("medianRounds", results.MedianRounds);
        writer.WriteNumber("calls", results.Calls);
        writer.WriteNumber("charactersSent", results.CharactersSent);
        writer.WriteNumber("charactersReceived", results.CharactersReceived);
        WriteCost(writer, results.Cost);
        writer.WriteEndObject();
        writer.WriteStartArray("results");
        foreach (AssistTaskRun run in results.Runs)
        {
            writer.WriteStartObject();
            writer.WriteString("task", run.Task);
            writer.WriteNumber("run", run.Run);
            writer.WriteBoolean("solved", run.Solved);
            if (run.SolvedRound is int round)
            {
                writer.WriteNumber("solvedRound", round);
            }
            else
            {
                writer.WriteNull("solvedRound");
            }

            writer.WriteNumber("roundsUsed", run.RoundsUsed);
            writer.WriteNumber("calls", run.Calls);
            writer.WriteNumber("charactersSent", run.CharactersSent);
            writer.WriteNumber("charactersReceived", run.CharactersReceived);
            WriteCost(writer, run.Cost);
            writer.WriteString("status", run.Status);
            writer.WriteStartArray("failures");
            foreach (string failure in run.Failures)
            {
                writer.WriteStringValue(failure);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteCost(Utf8JsonWriter writer, decimal? cost)
    {
        if (cost is decimal given)
        {
            writer.WriteNumber("cost", given);
        }
        else
        {
            writer.WriteNull("cost");
        }
    }

    public static string ResultsJson(AssistTaskResults results)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteJson(writer, results);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n") + "\n";
    }

    public static async Task WriteResultsAsync(string folder, AssistTaskResults results, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string path = Path.Combine(folder, ResultsFile);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, ResultsJson(results), Utf8NoMark, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
