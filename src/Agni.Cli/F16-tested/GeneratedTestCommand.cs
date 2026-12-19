using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class GeneratedTestCommand
{
    public const string Option = "--generated";

    public const string SeedOption = "--seed";

    public const string Detail =
        " With --generated it runs no written tests: for every function with an ensures line it makes up to 100 inputs that meet the function's requires lines, from a fixed seed (1, or --seed <n>), calls the function on the reference interpreter, and reports each function as TESTED, BROKEN or NOT TESTED. "
        + "The first failing input of a broken function, made as small as possible, is shown and saved as an ordinary test at the end of the file, so 'agni test' repeats it. It gives 1 when a function is broken.";

    private const string Indent = "      ";

    private static readonly UTF8Encoding Utf8NoMark = new(false);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (input.Operands.Count > 1)
        {
            return await NotAvailableAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        TimeSpan limit = TestCommand.TimeLimit(input);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(limit);
        var watch = Stopwatch.StartNew();
        (CheckedFile checkedFile, Diagnostic[] diagnostics) = await CheckAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            return await ReportNotBuiltAsync(source.Path, diagnostics, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (!input.Json)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        if (GeneratedTests.Candidates(program).Count == 0)
        {
            string message = $"{source.Path} has no function with an ensures line, so no generated tests ran.";
            return await ReportEmptyAsync(source.Path, diagnostics, message, limit, SeedOf(input), input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string current = string.Empty;
        GeneratedReport report;
        try
        {
            report = await GeneratedTests.RunAsync(program, new GeneratedTestOptions { Seed = SeedOf(input) }, name => current = name, timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            string message = $"The time limit of {TestCommand.Describe(limit)} for the whole run ran out while inputs were being generated for {current}, so it was stopped and no further functions were tested.";
            return await ReportTimedOutAsync(source.Path, diagnostics, current, message, limit, SeedOf(input), input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        Dictionary<string, Saving> saved = await SaveAsync(source, program, report, cancellationToken).ConfigureAwait(false);
        watch.Stop();
        int code = report.Broken == 0 ? ExitCodes.Success : ExitCodes.Failures;
        if (input.Json)
        {
            await WriteJsonAsync(source.Path, diagnostics, report, saved, code, watch.Elapsed, limit, output, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            foreach (GeneratedFunctionReport function in report.Functions)
            {
                string line = Line(function, saved.GetValueOrDefault(function.Name), source.Path);
                await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            await output.WriteLineAsync(Summary(report, watch.Elapsed).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static ulong SeedOf(CommandLineInput input) =>
        input.Options.TryGetValue(SeedOption, out string? text) && text is not null
        && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed)
            ? seed
            : GeneratedTestOptions.DefaultSeed;

    private static async Task<(CheckedFile File, Diagnostic[] Diagnostics)> CheckAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
        return (checkedFile, [.. checkedFile.AllDiagnostics]);
    }

    private enum SaveKind
    {
        Saved,
        AlreadySaved,
        NotSaved,
    }

    private sealed record Saving(SaveKind Kind, string TestName, string Reason);

    private static async Task<Dictionary<string, Saving>> SaveAsync(
        SingleFileCommands.SourceInput source, CoreProgram program, GeneratedReport report, CancellationToken cancellationToken)
    {
        var saved = new Dictionary<string, Saving>(StringComparer.Ordinal);
        var taken = new HashSet<string>(program.Tests.Select(static t => t.Name), StringComparer.Ordinal);
        string text = source.Text;
        foreach (GeneratedFunctionReport function in report.Functions.Where(static f => f.Outcome == GeneratedOutcome.Broken))
        {
            string body = SavedTest.Body(function);
            if (text.Contains(" {\n" + body + "}", StringComparison.Ordinal))
            {
                saved[function.Name] = new Saving(SaveKind.AlreadySaved, string.Empty, string.Empty);
                continue;
            }

            string name = SavedTest.Name(function, taken);
            string candidate = SavedTest.Append(text, name, body);
            string? problem = await RepeatsAsync(source.Path, candidate, name, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                saved[function.Name] = new Saving(SaveKind.NotSaved, string.Empty, problem);
                continue;
            }

            text = candidate;
            taken.Add(name);
            saved[function.Name] = new Saving(SaveKind.Saved, name, string.Empty);
        }

        if (!string.Equals(text, source.Text, StringComparison.Ordinal))
        {
            byte[] mark = source.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
            byte[] bytes = [.. mark, .. Utf8NoMark.GetBytes(text)];
            await File.WriteAllBytesAsync(source.Path, bytes, cancellationToken).ConfigureAwait(false);
        }

        return saved;
    }

    private static async Task<string?> RepeatsAsync(string path, string text, string name, CancellationToken cancellationToken)
    {
        (CheckedFile checkedFile, _) = await CheckAsync(path, text, cancellationToken).ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            Diagnostic first = checkedFile.AllDiagnostics.First(static d => d.Severity == Severity.Error);
            return "the test Agni wrote for it does not compile (" + first.Code + "), so it was not saved; this is a bug in agni, please report it";
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        CoreRunResult run = await CoreInterpreter
            .RunTestAsync(program, name, TextWriter.Null, new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget }, cancellationToken)
            .ConfigureAwait(false);
        return run.Outcome == CoreRunOutcome.Finished
            ? "the test Agni wrote for it did not fail when run again, so it was not saved; this is a bug in agni, please report it"
            : null;
    }

    private static string Line(GeneratedFunctionReport function, Saving? saving, string path)
    {
        var text = new StringBuilder();
        switch (function.Outcome)
        {
            case GeneratedOutcome.Tested:
                text.Append(CultureInfo.InvariantCulture, $"TESTED      {function.Name}  ({Inputs(function.InputsTried)}");
                if (function.InputsSkipped > 0)
                {
                    text.Append(CultureInfo.InvariantCulture, $"; {function.InputsSkipped} more did not meet its requires lines");
                }

                text.Append(')');
                break;
            case GeneratedOutcome.Broken:
                text.Append(CultureInfo.InvariantCulture, $"BROKEN      {function.Name}  (failed on input {function.InputsTried})");
                string input = string.Join(", ", function.FailingInput.Select(static i => i.Name + " = " + i.Text));
                text.Append('\n').Append(Indent).Append("input: ").Append(input.Length == 0 ? "none (it takes no parameters)" : input);
                foreach (string line in function.Message.Split('\n'))
                {
                    text.Append('\n').Append(Indent).Append(line);
                }

                text.Append('\n').Append(Indent).Append(saving switch
                {
                    { Kind: SaveKind.Saved } => $"saved as the test \"{saving.TestName}\" at the end of {path}; 'agni test' repeats it",
                    { Kind: SaveKind.AlreadySaved } => $"already saved as a test in {path}",
                    { Kind: SaveKind.NotSaved } => "not saved: " + saving.Reason,
                    _ => "not saved",
                });
                break;
            default:
                text.Append(CultureInfo.InvariantCulture, $"NOT TESTED  {function.Name}: {function.Reason}");
                break;
        }

        return text.ToString();
    }

    private static string Inputs(int count) => count == 1 ? "1 input" : count.ToString(CultureInfo.InvariantCulture) + " inputs";

    private static string Summary(GeneratedReport report, TimeSpan duration) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Result: {report.Tested} tested, {report.Broken} broken, {report.NotTested} not tested, {report.Functions.Count} total in {duration.TotalSeconds:0.0} s (seed {report.Seed}, up to {report.InputsPerFunction} inputs per function)");

    private static async Task<int> NotAvailableAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string message = "'agni test --generated' with a name filter is not built yet. Today it tests every function with an ensures line, as in 'agni test math.agni --generated'.";
        if (input.Json)
        {
            string json = AgniCommandLine.Json("test", w =>
            {
                w.WriteBoolean("ok", false);
                w.WriteString("status", "not-available");
                w.WriteString("feature", "F16");
                w.WriteString("message", message);
                w.WriteNumber("exitCode", ExitCodes.NotBuiltYet);
            });
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.NotBuiltYet;
    }

    private static async Task<int> ReportNotBuiltAsync(
        string path, Diagnostic[] diagnostics, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "not-built", ExitCodes.Failures, diagnostics, [],
                static w => w.WriteBoolean("generated", true), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            string summary = SingleFileCommands.Summary(path, diagnostics, []);
            await error.WriteLineAsync((summary + " No generated tests ran.").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> ReportEmptyAsync(
        string path, Diagnostic[] diagnostics, string message, TimeSpan limit, ulong seed, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "no-tests", ExitCodes.Success, diagnostics, [], w =>
            {
                WriteHeader(w, limit, seed);
                w.WriteString("message", message);
                WriteCounts(w, 0, 0, 0, 0, 0);
                w.WriteStartArray("functions");
                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> ReportTimedOutAsync(
        string path, Diagnostic[] diagnostics, string current, string message, TimeSpan limit, ulong seed, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "timed-out", ExitCodes.Failures, diagnostics, [], w =>
            {
                WriteHeader(w, limit, seed);
                w.WriteString("message", message);
                w.WriteString("running", current);
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(("TIMED OUT   " + current + "\n" + Indent + message).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static void WriteHeader(Utf8JsonWriter w, TimeSpan limit, ulong seed)
    {
        w.WriteBoolean("generated", true);
        w.WriteNumber("seed", seed);
        w.WriteNumber("inputsPerFunction", GeneratedTestOptions.DefaultInputs);
        w.WriteNumber("timeLimitSeconds", (long)limit.TotalSeconds);
    }

    private static void WriteCounts(Utf8JsonWriter w, int tested, int broken, int notTested, int total, long durationMs)
    {
        w.WriteNumber("tested", tested);
        w.WriteNumber("broken", broken);
        w.WriteNumber("notTested", notTested);
        w.WriteNumber("total", total);
        w.WriteNumber("durationMs", durationMs);
    }

    private static async Task WriteJsonAsync(
        string path,
        Diagnostic[] diagnostics,
        GeneratedReport report,
        Dictionary<string, Saving> saved,
        int code,
        TimeSpan duration,
        TimeSpan limit,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string status = report.Broken == 0 ? "passed" : "failed";
        await SingleFileCommands.WriteJsonAsync(output, "test", path, status, code, diagnostics, [], w =>
        {
            WriteHeader(w, limit, report.Seed);
            WriteCounts(w, report.Tested, report.Broken, report.NotTested, report.Functions.Count, (long)duration.TotalMilliseconds);
            w.WriteStartArray("functions");
            foreach (GeneratedFunctionReport function in report.Functions)
            {
                WriteFunction(w, function, saved.GetValueOrDefault(function.Name));
            }

            w.WriteEndArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteFunction(Utf8JsonWriter w, GeneratedFunctionReport function, Saving? saving)
    {
        w.WriteStartObject();
        w.WriteString("name", function.Name);
        w.WriteString("outcome", function.Outcome switch
        {
            GeneratedOutcome.Tested => "tested",
            GeneratedOutcome.Broken => "broken",
            _ => "not-tested",
        });
        w.WriteStartArray("promises");
        foreach (string promise in function.Promises)
        {
            w.WriteStringValue(promise);
        }

        w.WriteEndArray();
        w.WriteNumber("inputsTried", function.InputsTried);
        w.WriteNumber("inputsSkipped", function.InputsSkipped);
        if (function.Outcome == GeneratedOutcome.NotTested)
        {
            w.WriteString("reason", function.Reason);
        }

        if (function.Outcome == GeneratedOutcome.Broken)
        {
            w.WriteStartArray("failingInput");
            foreach (GeneratedInput input in function.FailingInput)
            {
                w.WriteStartObject();
                w.WriteString("name", input.Name);
                w.WriteString("value", input.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("message", function.Message);
            w.WriteString("saved", saving?.Kind switch
            {
                SaveKind.Saved => "saved",
                SaveKind.AlreadySaved => "already-saved",
                _ => "not-saved",
            });
            if (saving is { Kind: SaveKind.Saved })
            {
                w.WriteString("savedTest", saving.TestName);
            }

            if (saving is { Kind: SaveKind.NotSaved })
            {
                w.WriteString("reason", saving.Reason);
            }
        }

        w.WriteEndObject();
    }
}
