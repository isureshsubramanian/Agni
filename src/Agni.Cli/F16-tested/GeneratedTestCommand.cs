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

    public const string SaveOption = "--save";

    public const string SeedOption = "--seed";

    public const string Detail =
        " With --generated it runs no written tests: for every function with an ensures line or a range fit check in its body or requires lines it tries for 100 inputs that meet the requires lines, within the time limit, from a fixed seed (1, or --seed <n>), calls the function on the reference interpreter, and reports each function as TESTED, BROKEN, TOO SLOW or NOT TESTED. "
        + "The first failing input of a broken function, made as small as possible, is shown and saved as an ordinary test at the end of the file, so 'agni test' repeats it. Twin comparisons are saved when you include --save. TOO SLOW means an input used up the reference interpreter's step budget; it is not saved. It gives 1 when a function is broken or when every input of a function was too slow. "
        + "For a web program it also makes requests just inside and just outside every rule of the types and the route lines, and asks as one person for the rows of another; it lists what it tried, what failed and what it skipped, counts none of it as tests, and gives 1 when a request failed.";

    private const string Indent = "      ";

    private static readonly UTF8Encoding Utf8NoMark = new(false);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source,
        CheckedProgram checkedProgram,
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
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
        {
            return await ReportNotBuiltAsync(source.Path, diagnostics, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (!input.Json)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedProgram), cancellationToken).ConfigureAwait(false);
        EdgeReport? requests = await EdgeTests.RunAsync(source, checkedProgram, program, limit, cancellationToken).ConfigureAwait(false);
        if (requests is not null && !input.Json)
        {
            await output.WriteLineAsync(requests.Text().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        if (GeneratedTests.Candidates(program).Count == 0)
        {
            string message = $"{ShownPaths.Slashes(source.Path)} has no function with an ensures line or a range fit check, so no generated tests ran.";
            return await ReportEmptyAsync(source.Path, diagnostics, message, limit, SeedOf(input), requests, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        var saved = new Dictionary<GeneratedFunctionReport, Saving>();
        bool saveTwins = input.Options.ContainsKey(SaveOption);
        bool savedBefore = false;
        async Task SaveBrokenAsync(IReadOnlyList<GeneratedFunctionReport> functions)
        {
            foreach (var group in functions.Where(f => f.Outcome == GeneratedOutcome.Broken && (f.TwinSource is null || saveTwins) && !saved.ContainsKey(f))
                .GroupBy(f => f.TwinSource ?? source.Path, StringComparer.Ordinal).ToArray())
            {
                SingleFileCommands.SourceInput owner = group.Key == source.Path && !savedBefore ? source
                    : new SingleFileCommands.SourceInput(group.Key, await File.ReadAllBytesAsync(group.Key, cancellationToken).ConfigureAwait(false));
                await SaveAsync(owner, program, group, saved, timer.Token, cancellationToken).ConfigureAwait(false);
            }

            savedBefore = true;
        }

        string current = string.Empty;
        bool mainCalled = false;
        int inputsTried = 0;
        int depthSkipped = 0;
        int earlierDepthSkipped = 0;
        GeneratedReport report;
        try
        {
            var options = new GeneratedTestOptions
            {
                Seed = SeedOf(input),
                MainCalled = () => mainCalled = true,
                RetryRejectedRequirements = true,
                FirstRoundDone = SaveBrokenAsync,
                InputProgress = (tried, tooDeep) => (inputsTried, depthSkipped) = (tried, tooDeep),
            };
            report = await GeneratedTests.RunAsync(program, options, name =>
            {
                current = name;
                inputsTried = 0;
                earlierDepthSkipped += depthSkipped;
                depthSkipped = 0;
            }, timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            string message = $"The time limit of {TestCommand.Describe(limit)} for the whole run ran out while inputs were being generated for {current}. "
                + $"{Inputs(inputsTried)} ran for {current}, and no further functions were tested.";
            if (earlierDepthSkipped + depthSkipped > 0)
            {
                message += "\n" + DepthMessage;
            }

            return await ReportTimedOutAsync(source.Path, diagnostics, current, message, inputsTried, limit, SeedOf(input), mainCalled, requests, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        await SaveBrokenAsync(report.Functions).ConfigureAwait(false);

        foreach (GeneratedFunctionReport twin in report.Functions.Where(f => f.Outcome == GeneratedOutcome.Broken && !saveTwins))
        {
            if (twin.TwinSource is { } twinFile)
            {
                saved[twin] = new Saving(SaveKind.NotSaved, string.Empty, TwinNotAsked(ShownPaths.FromEntry(source.Path, twinFile), source.Path));
            }
        }
        watch.Stop();
        int code = report.Fails || requests is { Fails: true } ? ExitCodes.Failures : ExitCodes.Success;
        if (input.Json)
        {
            await WriteJsonAsync(source.Path, diagnostics, report, requests, saved, mainCalled, code, watch.Elapsed, limit, output, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            foreach (var group in Shown(report))
            {
                bool first = true;
                foreach (GeneratedFunctionReport function in group)
                {
                    string path = ShownPaths.FromEntry(source.Path, function.TwinSource ?? source.Path);
                    string line = Line(function, saved.GetValueOrDefault(function), path, first ? function.Name : "twin comparison");
                    await output.WriteLineAsync((first ? line : Indent + line.Replace("\n", "\n" + Indent, StringComparison.Ordinal)).AsMemory(), cancellationToken).ConfigureAwait(false);
                    first = false;
                }
            }

            await output.WriteLineAsync(MainLine(mainCalled).AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(Summary(report, watch.Elapsed).AsMemory(), cancellationToken).ConfigureAwait(false);
            if (NothingTested(report))
            {
                await output.WriteLineAsync("Nothing was tested. The lines above say why.".AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return code;
    }

    private static string MainLine(bool called) => called ? "main was called." : "main was not called.";

    private static ulong SeedOf(CommandLineInput input) =>
        input.Options.TryGetValue(SeedOption, out string? text) && text is not null
        && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed)
            ? seed
            : GeneratedTestOptions.DefaultSeed;

    private enum SaveKind
    {
        Saved,
        AlreadySaved,
        NotSaved,
    }

    private sealed record Saving(SaveKind Kind, string TestName, string Reason);

    private const int MostSavedTestCharacters = 20_000;

    private static async Task SaveAsync(SingleFileCommands.SourceInput source, CoreProgram program,
        IEnumerable<GeneratedFunctionReport> failures, Dictionary<GeneratedFunctionReport, Saving> saved, CancellationToken timeLimit, CancellationToken cancellationToken)
    {
        var taken = new HashSet<string>(program.Tests.Where(t => program.SourceAt(t.Span).Path == source.Path)
            .Select(t => program.ShownName(t.Name)), StringComparer.Ordinal);
        string text = source.Text.ReplaceLineEndings("\n");
        string original = text;
        HashSet<string> existing = await SavedTestBodies.OfAsync(source.Path, text, cancellationToken).ConfigureAwait(false);
        foreach (GeneratedFunctionReport function in failures)
        {
            string body = SavedTest.Body(function);
            if (existing.Contains(SavedTestBodies.Block(body)))
            {
                saved[function] = new Saving(SaveKind.AlreadySaved, string.Empty, string.Empty);
                continue;
            }

            if (body.Length > MostSavedTestCharacters)
            {
                saved[function] = new Saving(SaveKind.NotSaved, string.Empty,
                    $"the failing input is too long to save as a test (the test would be {body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)} characters, more than {MostSavedTestCharacters.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                continue;
            }

            string name = SavedTest.Name(function, taken);
            string candidate = SavedTest.Append(text, name, body);
            string? problem;
            try
            {
                (string? mismatch, string? unavailable) = await RepeatsAsync(source.Path, candidate, name, function.StopKey, timeLimit).ConfigureAwait(false);
                problem = unavailable ?? mismatch;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                problem = "the time limit for the whole run ran out while the test Agni wrote for it was being run again, so it was not saved";
            }
            catch (FileWriteException exception)
            {
                problem = ConfirmationWriteProblem(exception);
            }

            if (problem is not null)
            {
                saved[function] = new Saving(SaveKind.NotSaved, string.Empty, problem);
                continue;
            }

            text = candidate;
            taken.Add(name);
            existing.Add(SavedTestBodies.Block(body));
            saved[function] = new Saving(SaveKind.Saved, name, string.Empty);
        }

        if (!string.Equals(text, original, StringComparison.Ordinal))
        {
            string written = SavedTestBodies.Written(source.Text, original, text);
            byte[] mark = source.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
            byte[] bytes = [.. mark, .. Utf8NoMark.GetBytes(written)];
            try
            {
                await SavedTestBodies.ReplaceAsync(source.Path, source.Bytes, bytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                string reason = FileProblem.NotWritten(source.Path, exception);
                foreach (GeneratedFunctionReport failure in failures)
                {
                    if (saved[failure].Kind == SaveKind.Saved)
                    {
                        saved[failure] = new Saving(SaveKind.NotSaved, string.Empty, reason);
                    }
                }
            }
        }
    }

    internal static bool UsesWindowsLineEndings(string text)
    {
        int crlf = 0;
        int lf = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lf++;
                if (i > 0 && text[i - 1] == '\r')
                {
                    crlf++;
                }
            }
        }

        return crlf > 0 && crlf == lf;
    }

    internal static string TwinNotAsked(string twinFile, string path) =>
        "it was found by checking " + ShownPaths.Slashes(twinFile) + " against the file it refines, and such failures are saved only when you ask: "
        + "run" + CommandHint.Run("test", path, " --generated --save")[3..] + " to save it as a test";

    internal static string ConfirmationWriteProblem(FileWriteException exception) =>
        "the failing input was not confirmed in a compiled run, and no test was saved, because compiled confirmation could not write its files. "
        + FileProblem.NotWritten(exception.Target, exception);

    internal static string[] MissingTestUses(CheckedProgram program)
    {
        SourceFile entry = program.EntryFile.Tree.File;
        return [.. program.EntryFile.AllDiagnostics
            .Where(d => d.Code == DiagnosticCodes.UnknownName.Code && d.Location.File == entry
                && d.Location.Span.End < entry.Text.Length && entry.Text[d.Location.Span.End] == '.')
            .Select(d => entry.Text[d.Location.Span.Start..d.Location.Span.End])
            .Where(name => name != program.EntryFile.ModuleName && program.Files.ContainsKey(name))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(static name => "use " + name)];
    }

    internal static string MissingTestUsesMessage(IReadOnlyList<string> uses) =>
        "the test cannot be saved because the file needs " + string.Join(" and ", uses.Select(static use => "'" + use + "'"));

    internal static async Task<(string? Mismatch, string? Unavailable)> RepeatsAsync(
        string path, string text, string name, string expected, CancellationToken cancellationToken, string? ownerModule = null)
    {
        string folder = Path.Combine(Path.GetTempPath(), "agni-test", Guid.NewGuid().ToString("N"));
        try
        {
            CheckedProgram checkedProgram = await ProgramCommands.LoadAsync(path, text, cancellationToken).ConfigureAwait(false);
            string[] uses = MissingTestUses(checkedProgram);
            if (uses.Length > 0)
            {
                SyntaxNode? firstUse = checkedProgram.EntryFile.Tree.Root.ChildNode(SyntaxKind.UseLine);
                int insert = firstUse?.Span.Start ?? 0;
                if (firstUse is null && checkedProgram.EntryFile.Tree.Root.ChildNode(SyntaxKind.RefinesLine) is { } refines)
                {
                    int newline = text.IndexOf('\n', refines.Span.End);
                    insert = newline < 0 ? refines.Span.End : newline + 1;
                }

                string withUses = text.Insert(insert, string.Join("\n", uses) + "\n");
                checkedProgram = await ProgramCommands.LoadAsync(path, withUses, cancellationToken).ConfigureAwait(false);
            }

            if (checkedProgram.Files.Count == 1 && ownerModule is { } module)
            {
                string prefix = module + ".";
                expected = expected.StartsWith(prefix, StringComparison.Ordinal) ? expected[prefix.Length..]
                    : expected.Replace(" of " + prefix, " of ", StringComparison.Ordinal);
            }

            TestBuild build = await AgniTestCompiler
                .CompileAsync(checkedProgram, path, folder, ProjectTarget.Current, SingleFileCommands.CompileRoot(),
                    AgniCompiler.DefaultRuntimeLibraryPath, cancellationToken).ConfigureAwait(false);
            if (build.RuntimeAssetProblem is { } asset)
            {
                return (null, "the failing test could not be confirmed in a compiled run. " + asset);
            }

            if (build.Refused || build.Files is null)
            {
                Diagnostic? first = build.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
                if (build.Diagnostics.Any(static d => d.Code == DiagnosticCodes.JsonErrorMade.Code))
                {
                    return (null, "it was not run as a compiled test, because a JsonError or JsonProblem is made only by 'from_json' and 'to_json', so no test can hold this input");
                }

                string why = first is null ? string.Join("; ", build.Problems) : first.Code;
                return ("the test Agni wrote for it does not compile (" + why + "), so it was not saved; this is a bug in agni, please report it", null);
            }

            int index = build.TestNames.ToList().IndexOf(name);
            if (index < 0)
            {
                return ("the test Agni wrote for it was not found after compiling, so it was not saved; this is a bug in agni, please report it", null);
            }

            using var printed = new StringWriter(CultureInfo.InvariantCulture);
            using var stopped = new StringWriter(CultureInfo.InvariantCulture);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CodeGenTests.SelectorVariable] = CodeGenTests.SelectorFor(index),
                [Agni.Runtime.StopReport.Variable] = string.Empty,
            };
            int code = await ProgramRunner
                .RunAsync(DotnetHost.Executable(DotnetHost.Root()), build.Files.ProgramPath, [], environment, printed, stopped, cancellationToken)
                .ConfigureAwait(false);
            string again = StopReason.Key(stopped.ToString());
            if (code == Agni.Runtime.ProgramStop.ExitCode && string.Equals(again, expected, StringComparison.Ordinal))
            {
                return (null, uses.Length == 0 ? null : MissingTestUsesMessage(uses));
            }

            string seen = code == 0 && again.Length == 0 ? "it passed" : "it stopped with: " + (again.Length == 0 ? "exit code " + code.ToString(CultureInfo.InvariantCulture) : again);
            return ("the test Agni wrote for it did not fail the same way when compiled and run as 'agni test' runs it (" + seen + "), so it was not saved; this is a bug in agni, please report it", null);
        }
        finally
        {
            SingleFileCommands.TryDelete(folder);
        }
    }

    private static string Line(GeneratedFunctionReport function, Saving? saving, string path, string name)
    {
        var text = new StringBuilder();
        switch (function.Outcome)
        {
            case GeneratedOutcome.Tested:
                text.Append(CultureInfo.InvariantCulture, $"TESTED      {name}  ({Inputs(function.InputsTried)}");
                if (function.InputsWithJsonError is { } held)
                {
                    text.Append(CultureInfo.InvariantCulture, $", {(held == 0 ? "none" : held)} with a JsonError");
                    if (function.JsonErrorNote.Length > 0)
                    {
                        text.Append(" because ").Append(function.JsonErrorNote);
                    }
                }

                if (function.InputsSkipped > 0)
                {
                    text.Append(CultureInfo.InvariantCulture, $"; {function.InputsSkipped} more did not meet {function.InputRules}");
                }

                if (function.PackageSkipped > 0)
                {
                    text.Append(CultureInfo.InvariantCulture, $"; {function.PackageSkipped} more reached package code, which the checker does not run");
                }

                text.Append(')');
                if (function.TwinSource is not null)
                {
                    text.Append("  ").Append(function.Promises[0]);
                }

                break;
            case GeneratedOutcome.Broken:
                text.Append(CultureInfo.InvariantCulture, $"BROKEN      {name}  (failed on input {function.InputsTried})");
                string input = string.Join(", ", function.FailingInput.Select(static i => i.Name + " = " + i.Text));
                text.Append('\n').Append(Indent).Append("input: ").Append(input.Length == 0 ? "none (it takes no parameters)" : input);
                foreach (string line in function.Message.Split('\n'))
                {
                    text.Append('\n').Append(Indent).Append(line);
                }

                text.Append('\n').Append(Indent).Append(saving switch
                {
                    { Kind: SaveKind.Saved } => $"saved as the test \"{saving.TestName}\" at the end of {ShownPaths.Slashes(path)}; 'agni test' repeats it",
                    { Kind: SaveKind.AlreadySaved } => $"already saved as a test in {ShownPaths.Slashes(path)}",
                    { Kind: SaveKind.NotSaved } => "not saved: " + saving.Reason,
                    _ => "not saved",
                });
                break;
            case GeneratedOutcome.TooSlow:
                text.Append(CultureInfo.InvariantCulture, $"TOO SLOW    {name}  (input {function.SlowInput})");
                string slowInput = string.Join(", ", function.FailingInput.Select(static i => i.Name + " = " + i.Text));
                text.Append('\n').Append(Indent).Append("input: ").Append(slowInput.Length == 0 ? "none (it takes no parameters)" : slowInput);
                text.Append('\n').Append(Indent).Append(function.Message);
                text.Append('\n').Append(Indent).Append(SlowCount(function));
                if (function.InputsWithJsonError is { } slowHeld)
                {
                    text.Append(CultureInfo.InvariantCulture, $" {(slowHeld == 0 ? "None" : slowHeld)} of all inputs tried {(slowHeld == 1 ? "was" : "were")} with a JsonError");
                    text.Append(function.JsonErrorNote.Length > 0 ? ", because " + function.JsonErrorNote + "." : ".");
                }

                break;
            default:
                text.Append(CultureInfo.InvariantCulture, $"NOT TESTED  {name}: {function.Reason}");
                break;
        }

        if (function.DepthSkipped > 0)
        {
            text.Append('\n').Append(Indent).Append(DepthMessage);
        }

        return text.ToString();
    }

    private static string DepthMessage =>
        string.Create(CultureInfo.InvariantCulture, $"Some inputs were too deep for the test runner (limit: {CoreRunLimits.Default.MaxCallDepth:N0} nested calls).");

    private static string SlowCount(GeneratedFunctionReport function) =>
        function.NothingChecked
            ? (function.SlowInputs == 1 ? "The only input tried was too slow, so nothing was checked." : $"All {Inputs(function.SlowInputs)} tried were too slow, so nothing was checked.")
            : $"{function.SlowInputs.ToString(CultureInfo.InvariantCulture)} of {Inputs(function.InputsTried)} tried {(function.SlowInputs == 1 ? "was" : "were")} too slow; the other {(function.InputsTried - function.SlowInputs).ToString(CultureInfo.InvariantCulture)} kept every promise.";

    private static string Inputs(int count) => count == 1 ? "1 input" : count.ToString(CultureInfo.InvariantCulture) + " inputs";

    private static string Summary(GeneratedReport report, TimeSpan duration) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Result: {Count(report, GeneratedOutcome.Tested)} tested, {Count(report, GeneratedOutcome.Broken)} broken, {TooSlowCount(report)}{Count(report, GeneratedOutcome.NotTested)} not tested, {Shown(report).Count()} total in {duration.TotalSeconds:0.0} s (seed {report.Seed}, up to {report.InputsPerFunction} inputs per function)");

    private static bool NothingTested(GeneratedReport report) =>
        report.Functions.All(static function => function.Outcome == GeneratedOutcome.NotTested);

    private static string TooSlowCount(GeneratedReport report) =>
        Count(report, GeneratedOutcome.TooSlow) is int slow and > 0 ? slow.ToString(CultureInfo.InvariantCulture) + " too slow, " : string.Empty;

    private static IEnumerable<IGrouping<string, GeneratedFunctionReport>> Shown(GeneratedReport report) =>
        report.Functions.GroupBy(static function => function.Target, StringComparer.Ordinal);

    private static GeneratedOutcome Combined(IEnumerable<GeneratedFunctionReport> group) =>
        group.Any(static f => f.Outcome == GeneratedOutcome.Broken) ? GeneratedOutcome.Broken : group.First().Outcome;

    private static int Count(GeneratedReport report, GeneratedOutcome outcome) =>
        Shown(report).Count(group => Combined(group) == outcome);

    private static async Task<int> NotAvailableAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string message = "'agni test --generated' with a name filter is not built yet. Run it on all eligible functions, as in 'agni test math.agni --generated'.";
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
        string path, Diagnostic[] diagnostics, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "not-built", ExitCodes.Failures, diagnostics, [],
                static w =>
                {
                    w.WriteBoolean("generated", true);
                    w.WriteBoolean("mainCalled", false);
                }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            string summary = SingleFileCommands.Summary(path, diagnostics, []);
            await error.WriteLineAsync((summary + " No generated tests ran.\n" + MainLine(false)).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> ReportEmptyAsync(
        string path, Diagnostic[] diagnostics, string message, TimeSpan limit, ulong seed, EdgeReport? requests, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        int code = requests is { Fails: true } ? ExitCodes.Failures : ExitCodes.Success;
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, requests is { Fails: true } ? "failed" : "no-tests", code, diagnostics, [], w =>
            {
                WriteHeader(w, limit, seed);
                requests?.Write(w);
                w.WriteBoolean("mainCalled", false);
                w.WriteString("message", message);
                WriteCounts(w, 0, 0, 0, 0, 0, 0);
                w.WriteStartArray("functions");
                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(MainLine(false).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static async Task<int> ReportTimedOutAsync(
        string path, Diagnostic[] diagnostics, string current, string message, int inputsTried, TimeSpan limit, ulong seed, bool mainCalled, EdgeReport? requests, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "test", path, "timed-out", ExitCodes.Failures, diagnostics, [], w =>
            {
                WriteHeader(w, limit, seed);
                requests?.Write(w);
                w.WriteString("message", message);
                w.WriteString("running", current);
                w.WriteNumber("inputsTried", inputsTried);
                w.WriteBoolean("mainCalled", mainCalled);
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(("TIMED OUT   " + current + "\n" + Indent + message.Replace("\n", "\n" + Indent, StringComparison.Ordinal) + "\n" + MainLine(mainCalled)).AsMemory(), cancellationToken).ConfigureAwait(false);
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

    private static void WriteCounts(Utf8JsonWriter w, int tested, int broken, int tooSlow, int notTested, int total, long durationMs)
    {
        w.WriteNumber("tested", tested);
        w.WriteNumber("broken", broken);
        w.WriteNumber("tooSlow", tooSlow);
        w.WriteNumber("notTested", notTested);
        w.WriteNumber("total", total);
        w.WriteNumber("durationMs", durationMs);
    }

    private static async Task WriteJsonAsync(
        string path,
        Diagnostic[] diagnostics,
        GeneratedReport report,
        EdgeReport? requests,
        Dictionary<GeneratedFunctionReport, Saving> saved,
        bool mainCalled,
        int code,
        TimeSpan duration,
        TimeSpan limit,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string status = report.Fails || requests is { Fails: true } ? "failed" : NothingTested(report) ? "nothing-tested" : "passed";
        await SingleFileCommands.WriteJsonAsync(output, "test", path, status, code, diagnostics, [], w =>
        {
            WriteHeader(w, limit, report.Seed);
            requests?.Write(w);
            w.WriteBoolean("mainCalled", mainCalled);
            WriteCounts(w, Count(report, GeneratedOutcome.Tested), Count(report, GeneratedOutcome.Broken), Count(report, GeneratedOutcome.TooSlow), Count(report, GeneratedOutcome.NotTested), Shown(report).Count(), (long)duration.TotalMilliseconds);
            w.WriteStartArray("functions");
            foreach (var group in Shown(report))
            {
                GeneratedFunctionReport first = group.First();
                w.WriteStartObject();
                w.WriteString("name", first.Name);
                WriteFunction(w, path, first, saved.GetValueOrDefault(first), Combined(group));
                foreach (GeneratedFunctionReport twin in group.Skip(1))
                {
                    w.WriteStartObject("twinComparison");
                    WriteFunction(w, path, twin, saved.GetValueOrDefault(twin), twin.Outcome);
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteFunction(Utf8JsonWriter w, string path, GeneratedFunctionReport function, Saving? saving, GeneratedOutcome outcome)
    {
        w.WriteString("file", ShownPaths.FromEntry(path, ShownPaths.Source(function.TwinSource ?? path)));
        w.WriteString("outcome", outcome switch
        {
            GeneratedOutcome.Tested => "tested",
            GeneratedOutcome.Broken => "broken",
            GeneratedOutcome.TooSlow => "too-slow",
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
        if (function.PackageSkipped > 0)
        {
            w.WriteNumber("inputsReachingPackageCode", function.PackageSkipped);
        }
        if (function.InputsWithJsonError is { } withError)
        {
            w.WriteNumber("inputsWithJsonError", withError);
            if (function.JsonErrorNote.Length > 0)
            {
                w.WriteString("jsonErrorNote", function.JsonErrorNote);
            }
        }

        if (function.DepthSkipped > 0)
        {
            w.WriteNumber("inputsTooDeep", function.DepthSkipped);
            w.WriteString("depthMessage", DepthMessage);
        }

        if (function.Outcome == GeneratedOutcome.NotTested)
        {
            w.WriteString("reason", function.Reason);
        }

        if (function.Outcome == GeneratedOutcome.TooSlow)
        {
            w.WriteNumber("slowInput", function.SlowInput);
            w.WriteNumber("inputsTooSlow", function.SlowInputs);
            w.WriteStartArray("slowInputValues");
            foreach (GeneratedInput input in function.FailingInput)
            {
                w.WriteStartObject();
                w.WriteString("name", input.Name);
                w.WriteString("value", input.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("message", function.Message);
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
    }
}
