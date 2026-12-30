using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;

namespace Agni.Cli;

internal static class TestCommand
{
    public const string TimeLimitOption = "--time-limit";

    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromMinutes(10);

    public const string Detail =
        "Runs every test in one .agni file and in the program's own files it uses through 'use', directly or indirectly, each file once; tests inside packages never run. "
        + "Each test runs in its own compiled run and is reported; when tests come from more than one file, each file's tests follow a line 'Tests in <file>:'. A word after the file runs only the tests whose name contains it, as in 'agni test math.agni double'. "
        + "Gives 0 when every test passed or the file has no tests, and 1 when a test failed, the file has mistakes, no test name contains the filter, or the time limit of 10 minutes for the whole run ran out. --time-limit changes the limit, as in '--time-limit 30s', '--time-limit 5m' or '--time-limit 1h'; it must be at least 1 second and at most 24 hours."
        + GeneratedTestCommand.Detail;

    private const string Indent = "      ";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CheckedProgram program,
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (input.Options.Keys.Any(static o => o != TimeLimitOption && o != GeneratedTestCommand.Option && o != GeneratedTestCommand.SeedOption && o != GeneratedTestCommand.SaveOption))
        {
            return await NotAvailableAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<Diagnostic> notApproved = await ProgramCommands.LibraryApprovalsAsync(program, cancellationToken).ConfigureAwait(false);
        if (notApproved.Count > 0)
        {
            return await ReportNotBuiltAsync(source.Path, input.Operands.Count > 1 ? input.Operands[1] : null,
                new TestBuild([.. program.AllDiagnostics, .. notApproved], [], null, [], true), input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (!input.Json)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error,
                [.. await RequiredApprovals.MissingAsync(program, Severity.Warning, cancellationToken).ConfigureAwait(false)], [], cancellationToken).ConfigureAwait(false);
        }

        if (input.Options.ContainsKey(GeneratedTestCommand.Option))
        {
            return await GeneratedTestCommand.RunAsync(source, program, input, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? filter = input.Operands.Count > 1 ? input.Operands[1] : null;
        string folder = FilePaths.PrivateFolder("agni-test-");
        try
        {
            TestBuild build = await AgniTestCompiler
                .CompileAsync(program, source.Path, folder, ProjectTarget.Current, SingleFileCommands.CompileRoot(), AgniCompiler.DefaultRuntimeLibraryPath, cancellationToken)
                .ConfigureAwait(false);
            if (build.Refused)
            {
                return await ReportNotBuiltAsync(source.Path, filter, build, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            if (!input.Json)
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, build.Diagnostics, build.Problems, cancellationToken).ConfigureAwait(false);
            }

            if (build.TestNames.Count == 0 && filter is null)
            {
                return await ReportEmptyAsync(source.Path, filter, build, "no-tests", ExitCodes.Success,
                    $"{ShownPaths.Slashes(source.Path)} has no tests, so nothing ran. Write one as 'test \"name\" {{ assert ... }}'.",
                    input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            int[] selected = [.. Enumerable.Range(0, build.TestNames.Count)
                .Where(i => filter is null || build.TestNames[i].Contains(filter, StringComparison.Ordinal))];
            if (selected.Length == 0)
            {
                string names = string.Join(", ", build.TestNames.Take(20).Select(static n => $"\"{n}\""));
                if (build.TestNames.Count > 20)
                {
                    names += $", and {build.TestNames.Count - 20} more";
                }

                if (names.Length == 0)
                {
                    names = "(none)";
                }

                return await ReportEmptyAsync(source.Path, filter, build, "no-match", ExitCodes.Failures,
                    $"No test name in {ShownPaths.Slashes(source.Path)} contains '{filter}', so nothing ran. Its tests are: {names}.",
                    input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            string entry = ShownPaths.Source(source.Path);
            string FileOf(int index) => index < build.TestFiles.Count ? build.TestFiles[index] : entry;
            bool labelled = selected.Any(i => FileOf(i) != entry);
            var run = new TestRun(build.Files!.ProgramPath, TimeLimit(input));
            var results = new List<TestOutcome>();
            var watch = Stopwatch.StartNew();
            string? shownFile = null;
            foreach (int index in selected)
            {
                TestOutcome result = await run.RunOneAsync(index, build.TestNames[index], FileOf(index), cancellationToken).ConfigureAwait(false);
                results.Add(result);
                if (!input.Json)
                {
                    if (labelled && result.File != shownFile)
                    {
                        shownFile = result.File;
                        await output.WriteLineAsync($"Tests in {ShownPaths.Slashes(result.File)}:".AsMemory(), cancellationToken).ConfigureAwait(false);
                    }

                    await output.WriteLineAsync(Line(result).AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                if (result.Kind == OutcomeKind.TimedOut)
                {
                    break;
                }
            }

            watch.Stop();
            var summary = new RunSummary(results, selected.Length - results.Count, build.TestNames.Count - selected.Length, watch.Elapsed, run.Limit);
            int code = summary.AllPassed ? ExitCodes.Success : ExitCodes.Failures;
            if (input.Json)
            {
                await WriteResultJsonAsync(source.Path, filter, build, summary, code, output, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(summary.Text(filter).AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return code;
        }
        finally
        {
            SingleFileCommands.TryDelete(folder);
        }
    }

    internal static TimeSpan TimeLimit(CommandLineInput input) =>
        input.Options.TryGetValue(TimeLimitOption, out string? text) && text is not null && TryParseTimeLimit(text, out TimeSpan limit)
            ? limit
            : DefaultTimeLimit;

    internal static bool TryParseTimeLimit(string text, out TimeSpan limit)
    {
        limit = DefaultTimeLimit;
        if (text.Length < 2 || text[^1] is not ('s' or 'm' or 'h'))
        {
            return false;
        }

        if (!int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1)
        {
            return false;
        }

        long seconds = text[^1] switch
        {
            'h' => number * 3600L,
            'm' => number * 60L,
            _ => number,
        };
        if (seconds > 86_400)
        {
            return false;
        }

        limit = TimeSpan.FromSeconds(seconds);
        return true;
    }

    internal static string Describe(TimeSpan limit) =>
        limit.TotalSeconds % 3600 == 0
            ? Plural((int)limit.TotalHours, "hour")
            : limit.TotalSeconds % 60 == 0
                ? Plural((int)limit.TotalMinutes, "minute")
                : Plural((int)limit.TotalSeconds, "second");

    private static string Plural(int count, string word) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {word}{(count == 1 ? string.Empty : "s")}");

    private static string Line(TestOutcome result)
    {
        var text = new StringBuilder();
        string word = result.Kind == OutcomeKind.Passed ? "PASS" : "FAIL";
        text.Append(CultureInfo.InvariantCulture, $"{word}  {result.Name}  ({result.Duration.TotalMilliseconds:0} ms)");
        if (result.Kind != OutcomeKind.Passed)
        {
            string separator = result.Output.Length > 0 && !result.Output.EndsWith('\n') ? "\n" : string.Empty;
            foreach (string line in (result.Output + separator + result.Message).TrimEnd('\n').Split('\n'))
            {
                text.Append('\n').Append(Indent).Append(line);
            }
        }

        return text.ToString();
    }

    private static async Task<int> NotAvailableAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string options = string.Join(", ", input.Options.Keys.Where(static o => o != TimeLimitOption && o != GeneratedTestCommand.Option && o != GeneratedTestCommand.SeedOption && o != GeneratedTestCommand.SaveOption).Order(StringComparer.Ordinal));
        string message = $"'agni test' with {options} is not built yet. Today it runs the tests of one file, as in 'agni test hello.agni'.";
        if (input.Json)
        {
            string json = AgniCommandLine.FailureJson("test", "not-available", message, ExitCodes.NotBuiltYet);
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.NotBuiltYet;
    }

    private static async Task<int> ReportNotBuiltAsync(
        string path, string? filter, TestBuild build, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "not-built", ExitCodes.Failures, build.Diagnostics, build.Problems,
                w => WriteFilter(w, filter), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, build.Diagnostics, build.Problems, cancellationToken).ConfigureAwait(false);
            string summary = SingleFileCommands.Summary(path, build.Diagnostics, build.Problems);
            await error.WriteLineAsync((summary + " No tests ran.").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> ReportEmptyAsync(
        string path,
        string? filter,
        TestBuild build,
        string status,
        int code,
        string message,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, status, code, build.Diagnostics, build.Problems, w =>
            {
                WriteFilter(w, filter);
                w.WriteString("message", message);
                if (status == "no-match")
                {
                    w.WriteNumber("code", ExitCodes.Usage);
                }

                WriteCounts(w, 0, 0, 0, 0, build.TestNames.Count, 0);
                w.WriteStartArray("tests");
                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await (code == ExitCodes.Success ? output : error).WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static async Task WriteResultJsonAsync(
        string path, string? filter, TestBuild build, RunSummary summary, int code, TextWriter output, CancellationToken cancellationToken)
    {
        string status = summary.TimedOut ? "timed-out" : summary.AllPassed ? "passed" : "failed";
        await SingleFileCommands.WriteJsonAsync(output, "test", path, status, code, build.Diagnostics, build.Problems, w =>
        {
            WriteFilter(w, filter);
            WriteCounts(w, summary.Passed, summary.Failed, summary.Results.Count, summary.NotRun, summary.FilteredOut,
                (long)summary.Duration.TotalMilliseconds);
            w.WriteNumber("timeLimitSeconds", (long)summary.Limit.TotalSeconds);
            w.WriteStartArray("tests");
            foreach (TestOutcome result in summary.Results)
            {
                w.WriteStartObject();
                w.WriteString("name", result.Name);
                w.WriteString("file", result.File);
                w.WriteString("outcome", result.Kind switch
                {
                    OutcomeKind.Passed => "passed",
                    OutcomeKind.TimedOut => "timed-out",
                    _ => "failed",
                });
                w.WriteNumber("durationMs", (long)result.Duration.TotalMilliseconds);
                JsonText.WriteLong(w, "output", result.Output);
                if (result.Kind != OutcomeKind.Passed)
                {
                    JsonText.WriteLong(w, "message", result.Message.TrimEnd('\n'));
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteFilter(Utf8JsonWriter w, string? filter)
    {
        if (filter is null)
        {
            w.WriteNull("filter");
        }
        else
        {
            w.WriteString("filter", filter);
        }
    }

    private static void WriteCounts(Utf8JsonWriter w, int passed, int failed, int total, int notRun, int filteredOut, long durationMs)
    {
        w.WriteNumber("passed", passed);
        w.WriteNumber("failed", failed);
        w.WriteNumber("total", total);
        w.WriteNumber("notRun", notRun);
        w.WriteNumber("filteredOut", filteredOut);
        w.WriteNumber("durationMs", durationMs);
    }

    private enum OutcomeKind
    {
        Passed,
        Failed,
        TimedOut,
    }

    private sealed record TestOutcome(string Name, string File, OutcomeKind Kind, TimeSpan Duration, string Output, string Message);

    private sealed record RunSummary(IReadOnlyList<TestOutcome> Results, int NotRun, int FilteredOut, TimeSpan Duration, TimeSpan Limit)
    {
        public int Passed => Results.Count(static r => r.Kind == OutcomeKind.Passed);

        public int Failed => Results.Count - Passed;

        public bool TimedOut => Results.Any(static r => r.Kind == OutcomeKind.TimedOut);

        public bool AllPassed => Failed == 0 && NotRun == 0;

        public string Text(string? filter)
        {
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"Result: {Passed} passed, {Failed} failed, {Results.Count} total in {Duration.TotalSeconds:0.0} s");
            if (NotRun > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"; {NotRun} not run because the time limit ran out");
            }

            if (FilteredOut > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"; {FilteredOut} left out because the name does not contain '{filter}'");
            }

            return text.ToString();
        }
    }

    private sealed class TestRun(string programPath, TimeSpan limit)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly string _dotnet = DotnetHost.Executable(DotnetHost.Root());

        public TimeSpan Limit => limit;

        public async Task<TestOutcome> RunOneAsync(int index, string name, string file, CancellationToken cancellationToken)
        {
            using var printed = new StringWriter(CultureInfo.InvariantCulture);
            using var stopped = new StringWriter(CultureInfo.InvariantCulture);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            TimeSpan left = limit - _clock.Elapsed;
            timer.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CodeGenTests.SelectorVariable] = CodeGenTests.SelectorFor(index),
                [Agni.Runtime.StopReport.Variable] = string.Empty,
            };
            var watch = Stopwatch.StartNew();
            int code;
            try
            {
                code = await ProgramRunner.RunAsync(_dotnet, programPath, [], environment, printed, stopped, true, timer.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                string message = $"The time limit of {Describe(limit)} for the whole run ran out while this test was running, so it was stopped and no further tests ran.";
                return new TestOutcome(name, file, OutcomeKind.TimedOut, watch.Elapsed, Normalize(printed), message);
            }

            string error = Normalize(stopped);
            string output = Normalize(printed);
            return code switch
            {
                0 => new TestOutcome(name, file, OutcomeKind.Passed, watch.Elapsed, output, string.Empty),
                Agni.Runtime.ProgramStop.ExitCode => new TestOutcome(name, file, OutcomeKind.Failed, watch.Elapsed, output, error),
                _ => new TestOutcome(name, file, OutcomeKind.Failed, watch.Elapsed, output,
                    string.Create(CultureInfo.InvariantCulture, $"The test ended unexpectedly with exit code {code}.\n") + error),
            };
        }

        private static string Normalize(StringWriter writer) => writer.ToString().ReplaceLineEndings("\n");
    }
}
