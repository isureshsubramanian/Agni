using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Lock;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ExampleCommand
{
    public const string ExamplesOption = "--examples";

    public const string AnswerOption = "--answer";

    public const string Detail =
        " With --examples it shows up to 3 example cases for every function with an ensures line, each with an id, its inputs and the result the code gives, "
        + "and asks whether the result is correct. A person answers with --answer, as in '--answer total-1=yes,total-2=no'. A yes is saved as an ordinary test "
        + "at the end of the file, so 'agni test' repeats it. A no is flagged with the case shown: the promise allows the result, but the person says it is wrong. "
        + "Saved examples that no longer hold are reported. It gives 1 when an answer is flagged or a saved example fails.";

    private const string Indent = "      ";

    private static readonly UTF8Encoding Utf8NoMark = new(false);

    public static bool Wanted(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Options.ContainsKey(ExamplesOption) || input.Options.ContainsKey(AnswerOption);
    }

    private enum CaseState
    {
        Asked,
        Approved,
        Saved,
        Flagged,
        NotSaved,
    }

    private sealed record CaseReport(ExampleCase Case, CaseState State, string Detail);

    private sealed record FailingExample(string Test, int Line, string Message);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        (Dictionary<string, bool>? answers, IReadOnlyList<string> answerProblems) = ParseAnswers(input.Options.GetValueOrDefault(AnswerOption));
        if (answers is null)
        {
            return await AgniCommandLine.ReportUsageAsync(answerProblems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (CheckedFile checkedFile, Diagnostic[] diagnostics) = await CheckAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            return await ReportErrorsAsync(source.Path, diagnostics, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ExampleFunction> functions = await ExampleCases.MakeAsync(program, cancellationToken).ConfigureAwait(false);
        var known = functions.SelectMany(static f => f.Cases).ToDictionary(static c => c.Id, StringComparer.Ordinal);
        string[] unknown = [.. answers.Keys.Where(id => !known.ContainsKey(id)).Order(StringComparer.Ordinal)];
        if (unknown.Length > 0)
        {
            string[] changed = [.. unknown.Where(id => known.Keys.Any(k => id.LastIndexOf('-') > 0 && id[..id.LastIndexOf('-')] == k[..k.LastIndexOf('-')]))];
            if (changed.Length > 0)
            {
                string message = (changed.Length == 1 ? $"The example case changed since it was shown: {changed[0]} is no longer offered" : $"The example cases changed since they were shown: {string.Join(", ", changed)} are no longer offered")
                    + $", so no answer was used. Run --examples again ('agni contracts {source.Path} --examples') and answer with the new ids.";
                var diagnostic = new Diagnostic(DiagnosticCodes.ExampleChanged.Code, Severity.Error, message,
                    new SourceLocation(new SourceFile(source.Path, source.Text), new TextSpan(0, 0)));
                if (input.Json)
                {
                    await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "errors", ExitCodes.Failures, [.. diagnostics, diagnostic], [], w =>
                    {
                        w.WriteBoolean("examples", true);
                        w.WriteString("message", message);
                    }, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await SingleFileCommands.WriteDiagnosticsAsync(error, [.. diagnostics, diagnostic], [], cancellationToken).ConfigureAwait(false);
                }

                return ExitCodes.Failures;
            }

            string offered = known.Count == 0 ? "This file offers no examples." : "The examples offered are " + string.Join(", ", known.Keys) + ".";
            string problem = $"--answer names {Ids(unknown)} that this file does not offer. {offered} Run 'agni contracts {source.Path} --examples' to see them.";
            return await AgniCommandLine.ReportUsageAsync([problem], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<FailingExample> failing = await FailingAsync(program, functions, cancellationToken).ConfigureAwait(false);
        Dictionary<string, CaseReport> reports = await AnswerAsync(source, program, functions, answers, cancellationToken).ConfigureAwait(false);
        int flagged = reports.Values.Count(static r => r.State is CaseState.Flagged or CaseState.NotSaved);
        int code = flagged == 0 && failing.Count == 0 ? ExitCodes.Success : ExitCodes.Failures;
        if (input.Json)
        {
            await WriteJsonAsync(source.Path, diagnostics, functions, reports, failing, code, output, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(Text(source.Path, functions, reports, failing).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static string Ids(string[] ids) =>
        ids.Length == 1 ? "the example " + ids[0] : "the examples " + string.Join(", ", ids);

    private static (Dictionary<string, bool>? Answers, IReadOnlyList<string> Problems) ParseAnswers(string? text)
    {
        var answers = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (text is null)
        {
            return (answers, []);
        }

        var problems = new List<string>();
        foreach (string part in text.Split(','))
        {
            string item = part.Trim();
            int equals = item.LastIndexOf('=');
            string id = equals < 0 ? item : item[..equals].Trim();
            string word = equals < 0 ? string.Empty : item[(equals + 1)..].Trim();
            if (id.Length == 0 || word is not ("yes" or "no"))
            {
                problems.Add($"--answer needs answers written as id=yes or id=no, separated by commas, as in --answer total-1=yes,total-2=no, but '{item}' was given.");
                continue;
            }

            if (MissesFingerprint(id))
            {
                problems.Add($"--answer names {id}, which is missing its four-character fingerprint: an id needs its fingerprint, like total-1-a3f9 (the function, the case number and the fingerprint). Run 'agni contracts <file> --examples' to see the full ids.");
                continue;
            }

            if (!answers.TryAdd(id, word == "yes"))
            {
                problems.Add($"--answer answers {id} twice; give one answer for each example.");
            }
        }

        return problems.Count > 0 ? (null, problems) : (answers, problems);
    }

    private static bool MissesFingerprint(string id)
    {
        string[] parts = id.Split('-');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 && parts[1].All(char.IsAsciiDigit);
    }

    private static async Task<(CheckedFile File, Diagnostic[] Diagnostics)> CheckAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
        return (checkedFile, [.. checkedFile.AllDiagnostics]);
    }

    private static async Task<IReadOnlyList<FailingExample>> FailingAsync(
        CoreProgram program, IReadOnlyList<ExampleFunction> functions, CancellationToken cancellationToken)
    {
        var failing = new List<FailingExample>();
        foreach (CoreFunction test in program.Tests)
        {
            if (!functions.Any(f => test.Name.StartsWith(ExampleCases.TestPrefix(f.Name), StringComparison.Ordinal)))
            {
                continue;
            }

            CoreRunResult run = await CoreInterpreter
                .RunTestAsync(program, test.Name, TextWriter.Null, new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget }, cancellationToken)
                .ConfigureAwait(false);
            if (run.Outcome != CoreRunOutcome.Finished)
            {
                failing.Add(new FailingExample(test.Name, program.Source.GetLine(test.NameSpan.Start), (run.StopMessage ?? "The test did not finish.").TrimEnd('\n')));
            }
        }

        return failing;
    }

    private static async Task<Dictionary<string, CaseReport>> AnswerAsync(
        SingleFileCommands.SourceInput source,
        CoreProgram program,
        IReadOnlyList<ExampleFunction> functions,
        Dictionary<string, bool> answers,
        CancellationToken cancellationToken)
    {
        var reports = new Dictionary<string, CaseReport>(StringComparer.Ordinal);
        var taken = new HashSet<string>(program.Tests.Select(static t => t.Name), StringComparer.Ordinal);
        string text = source.Text.ReplaceLineEndings("\n");
        string original = text;
        HashSet<string> existing = await SavedTestBodies.OfAsync(source.Path, text, cancellationToken).ConfigureAwait(false);
        string baselinePath = Baseline.PathFor(source.Path);
        JsonNode? baseline = null;
        if (File.Exists(baselinePath))
        {
            string stored = await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false);
            if (Baseline.Read(stored).Baseline is not null)
            {
                baseline = JsonNode.Parse(stored);
            }
        }

        JsonArray rejected = baseline?["rejectedExamples"] as JsonArray ?? new JsonArray();
        bool changed = false;
        foreach (ExampleCase example in functions.SelectMany(static f => f.Cases))
        {
            bool approved = existing.Contains(SavedTestBodies.Block(example.TestBody));
            if (!answers.TryGetValue(example.Id, out bool yes))
            {
                reports[example.Id] = new CaseReport(example, rejected.Any(r => r?["function"]?.GetValue<string>() == example.Function && r?["reading"]?.GetValue<string>() == example.Reading) ? CaseState.Flagged : approved ? CaseState.Approved : CaseState.Asked, string.Empty);
                continue;
            }

            if (!yes)
            {
                if (!rejected.Any(r => r?["function"]?.GetValue<string>() == example.Function && r?["reading"]?.GetValue<string>() == example.Reading))
                {
                    rejected.Add(new JsonObject { ["function"] = example.Function, ["reading"] = example.Reading, ["inputs"] = JsonSerializer.SerializeToNode(example.Inputs.Select(static i => new { name = i.Name, text = i.Text })), ["result"] = example.Result, ["fingerprint"] = example.Id[^4..] });
                    changed = true;
                }

                reports[example.Id] = new CaseReport(example, CaseState.Flagged, baseline is null ? "\n      This no is not remembered until the file is approved." : string.Empty);
                continue;
            }

            if (approved)
            {
                reports[example.Id] = new CaseReport(example, CaseState.Approved, string.Empty);
                continue;
            }

            string name = FreeName(example.Function, taken);
            string candidate = SavedTest.Append(text, name, example.TestBody);
            string? problem = await HoldsAsync(source.Path, candidate, name, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                reports[example.Id] = new CaseReport(example, CaseState.NotSaved, problem);
                continue;
            }

            text = candidate;
            taken.Add(name);
            existing.Add(SavedTestBodies.Block(example.TestBody));
            reports[example.Id] = new CaseReport(example, CaseState.Saved, name);
        }

        if (!string.Equals(text, original, StringComparison.Ordinal))
        {
            byte[] mark = source.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
            string written = SavedTestBodies.Written(source.Text, original, text);
            await File.WriteAllBytesAsync(source.Path, [.. mark, .. Utf8NoMark.GetBytes(written)], cancellationToken).ConfigureAwait(false);
        }

        if (changed && baseline is not null)
        {
            baseline["rejectedExamples"] = rejected.DeepClone();
            await File.WriteAllTextAsync(baselinePath, baseline.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", cancellationToken).ConfigureAwait(false);
        }

        return reports;
    }

    private static string FreeName(string function, HashSet<string> taken)
    {
        int number = 1;
        while (taken.Contains(ExampleCases.TestName(function, number)))
        {
            number++;
        }

        return ExampleCases.TestName(function, number);
    }

    private static async Task<string?> HoldsAsync(string path, string text, string name, CancellationToken cancellationToken)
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
            ? null
            : "the test Agni wrote for it did not pass when run, so it was not saved; this is a bug in agni, please report it";
    }

    private static IEnumerable<string> Ensures(ExampleFunction function) =>
        function.Promises.Where(static p => p.StartsWith("ensures ", StringComparison.Ordinal));

    private static string Text(string path, IReadOnlyList<ExampleFunction> functions, Dictionary<string, CaseReport> reports, IReadOnlyList<FailingExample> failing)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Examples for {path} (seed {ExampleCases.Seed}). Answer with --answer id=yes or id=no, separated by commas.\n");
        foreach (ExampleFunction function in functions)
        {
            text.Append('\n');
            if (function.Cases.Count == 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"NO EXAMPLES {function.Name}: {function.Reason}\n");
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $"{function.Name}  ({string.Join("; ", function.Promises)})\n");
            foreach (ExampleCase example in function.Cases)
            {
                CaseReport report = reports[example.Id];
                string inputs = example.Inputs.Count == 0 ? "no inputs" : string.Join(", ", example.Inputs.Select(static i => i.Name + " = " + i.Text));
                text.Append(CultureInfo.InvariantCulture, $"  {Word(report.State),-11} {example.Id}  {inputs} gives {example.Result}");
                text.Append(report.State switch
                {
                    CaseState.Asked => ": correct?",
                    CaseState.Approved => " (approved, saved as a test)",
                    CaseState.Saved => $"\n{Indent}saved as the test \"{report.Detail}\" at the end of {path}; 'agni test' repeats it",
                    CaseState.Flagged => "\n" + Indent + FlagMessage(function, example).Replace("\n", "\n" + Indent, StringComparison.Ordinal) + report.Detail,
                    _ => "\n" + Indent + "not saved: " + report.Detail,
                });
                text.Append('\n');
            }
        }

        foreach (FailingExample example in failing)
        {
            text.Append('\n').Append(CultureInfo.InvariantCulture, $"FAILING     the approved example \"{example.Test}\" ({path}:{example.Line}) no longer holds\n");
            foreach (string line in example.Message.Split('\n'))
            {
                text.Append(Indent).Append(line).Append('\n');
            }

            text.Append(Indent).Append("A person approved this result. Put the code back so it gives the approved result, or ask a person to review the change.\n");
        }

        int total = reports.Count;
        int asked = reports.Values.Count(static r => r.State == CaseState.Asked);
        int approved = reports.Values.Count(static r => r.State is CaseState.Approved or CaseState.Saved);
        int flagged = reports.Values.Count(static r => r.State is CaseState.Flagged or CaseState.NotSaved);
        text.Append('\n').Append(CultureInfo.InvariantCulture,
            $"Result: {total} examples, {approved} approved, {flagged} flagged, {asked} waiting for an answer; {failing.Count} approved example{(failing.Count == 1 ? string.Empty : "s")} failing");
        return text.ToString();
    }

    private static string Word(CaseState state) => state switch
    {
        CaseState.Asked => "ASK",
        CaseState.Approved => "APPROVED",
        CaseState.Saved => "SAVED",
        CaseState.Flagged => "FLAGGED",
        _ => "NOT SAVED",
    };

    private static string FlagMessage(ExampleFunction function, ExampleCase example)
    {
        string[] ensures = [.. Ensures(function)];
        string promise = ensures.Length == 1 ? "its promise '" + ensures[0] + "'" : "its promises '" + string.Join("' and '", ensures) + "'";
        return $"You answered no, but the code gives {example.Result} and {promise} allow{(ensures.Length == 1 ? "s" : string.Empty)} it, so your answer and the promise disagree.\n"
            + $"Either the promise is too weak to rule out this result (then correct the promise so it does, and the code with it), or the answer is mistaken.";
    }

    private static async Task<int> ReportErrorsAsync(
        string path, Diagnostic[] diagnostics, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", path, "errors", ExitCodes.Failures, diagnostics, [], static w => w.WriteBoolean("examples", true), cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync((SingleFileCommands.Summary(path, diagnostics, []) + " No examples are shown until the file has no errors.").AsMemory(), cancellationToken)
                .ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task WriteJsonAsync(
        string path,
        Diagnostic[] diagnostics,
        IReadOnlyList<ExampleFunction> functions,
        Dictionary<string, CaseReport> reports,
        IReadOnlyList<FailingExample> failing,
        int code,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string status = code == ExitCodes.Success ? "examples" : "flagged";
        await SingleFileCommands.WriteJsonAsync(output, "contracts", path, status, code, diagnostics, [], w =>
        {
            w.WriteBoolean("examples", true);
            w.WriteNumber("seed", ExampleCases.Seed);
            w.WriteStartArray("functions");
            foreach (ExampleFunction function in functions)
            {
                WriteFunction(w, function, reports);
            }

            w.WriteEndArray();
            w.WriteStartArray("failingExamples");
            foreach (FailingExample example in failing)
            {
                w.WriteStartObject();
                w.WriteString("test", example.Test);
                w.WriteNumber("line", example.Line);
                w.WriteString("message", example.Message);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteFunction(Utf8JsonWriter w, ExampleFunction function, Dictionary<string, CaseReport> reports)
    {
        w.WriteStartObject();
        w.WriteString("name", function.Name);
        w.WriteStartArray("promises");
        foreach (string promise in function.Promises)
        {
            w.WriteStringValue(promise);
        }

        w.WriteEndArray();
        if (function.Cases.Count == 0)
        {
            w.WriteString("reason", function.Reason);
        }

        w.WriteStartArray("cases");
        foreach (ExampleCase example in function.Cases)
        {
            CaseReport report = reports[example.Id];
            w.WriteStartObject();
            w.WriteString("id", example.Id);
            w.WriteStartArray("inputs");
            foreach (GeneratedInput input in example.Inputs)
            {
                w.WriteStartObject();
                w.WriteString("name", input.Name);
                w.WriteString("value", input.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("result", example.Result);
            w.WriteString("reading", example.Reading);
            w.WriteString("state", report.State switch
            {
                CaseState.Asked => "asked",
                CaseState.Approved => "approved",
                CaseState.Saved => "saved",
                CaseState.Flagged => "flagged",
                _ => "not-saved",
            });
            if (report.State == CaseState.Saved)
            {
                w.WriteString("savedTest", report.Detail);
            }

            if (report.State == CaseState.Flagged)
            {
                w.WriteString("message", FlagMessage(function, example).Replace('\n', ' ') + report.Detail);
            }

            if (report.State == CaseState.NotSaved)
            {
                w.WriteString("reason", report.Detail);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }
}
