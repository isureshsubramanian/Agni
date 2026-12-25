using System.Globalization;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed record ExplainSubject(string Path, int? Line, string? Id);

internal static class ExplainCommand
{
    private sealed record Match(ExplainGoal Goal, IReadOnlyList<string> Known, CoreProgram Program, string? Entry);

    public const string Detail =
        "Use file.agni:12 to explain goals on line 12, or file.agni:total to explain goals with the id total from agni verify --json. "
        + "When the current folder contains exactly one .agni file, an id alone also works.";

    public const string HelpDetail = Detail
        + " For a pub function it also says what the function can touch and through which calls: reads database, changes database, network, reads files, writes files, other .NET code.";

    public static async Task<(ExplainSubject? Subject, string? Problem)> ParseSubjectAsync(IReadOnlyList<string> operands, CancellationToken cancellationToken)
    {
        string malformed = DiagnosticCodes.ExplainSubjectMalformed.Code + ": 'agni explain' takes one subject. " + Detail;
        if (operands.Count != 1 || string.IsNullOrWhiteSpace(operands[0]))
        {
            return (null, malformed);
        }

        string subject = operands[0];
        int testId = subject.EndsWith('"') ? subject.IndexOf(".agni:test \"", SingleFileCommands.ExtensionComparison) : -1;
        int separator = subject.StartsWith("test \"", StringComparison.Ordinal) ? -1
            : testId >= 0 ? testId
            : subject.LastIndexOf(".agni:", SingleFileCommands.ExtensionComparison);
        if (separator >= 0)
        {
            int endOfPath = separator + ".agni".Length;
            string target = subject[(endOfPath + 1)..];
            string path = subject[..endOfPath];
            if (int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out int line) && line > 0)
            {
                return (new ExplainSubject(path, line, null), null);
            }

            return IsId(target) ? (new ExplainSubject(path, null, target), null) : (null, malformed);
        }

        if (!IsId(subject) || subject.EndsWith(".agni", SingleFileCommands.ExtensionComparison))
        {
            return (null, malformed);
        }

        try
        {
            string[] paths = [.. Directory.EnumerateFiles(".", "*.agni").Where(static p => p.EndsWith(".agni", SingleFileCommands.ExtensionComparison)).Take(2)];
            if (paths.Length > 1)
            {
                paths = [.. await ExplainProgram.EntriesAsync(".", null, cancellationToken).ConfigureAwait(false)];
            }

            return paths.Length == 1
                ? (new ExplainSubject(Path.GetFileName(paths[0]), null, subject), null)
                : (null, malformed + " Give the file with the id when there is no single .agni file in the current folder.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, malformed + " The current folder could not be read.");
        }
    }

    private static bool IsId(string text) =>
        text.Length > 0
        && ((text.Length > "test \"".Length && text.StartsWith("test \"", StringComparison.Ordinal) && text.EndsWith('"'))
            || ((char.IsLetter(text[0]) || text[0] == '_') && !text.Any(char.IsControl)
                && !text.Any(char.IsWhiteSpace) && !text.Contains('/') && !text.Contains('\\')
                && (!text.Contains(':') || text.Contains(".fn@", StringComparison.Ordinal))));

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, ExplainSubject subject, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string namedPath = Path.GetFullPath(source.Path);
        CheckedProgram checkedProgram;
        try
        {
            checkedProgram = await ProgramCommands.LoadAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            string problem = exception.Message.StartsWith("AGNI", StringComparison.Ordinal)
                ? exception.Message
                : $"{DiagnosticCodes.ModuleFileMissing.Code}: {exception.Message}";
            return await AgniCommandLine.ReportUsageAsync([problem], json, output, error, cancellationToken).ConfigureAwait(false);
        }

        CheckedFile checkedFile = checkedProgram.Files.Values.FirstOrDefault(file => Same(file.Tree.File.Path, namedPath)) ?? checkedProgram.EntryFile;
        bool severalFiles = checkedProgram.Files.Count > 1;
        string Shown(SourceFile file) => Same(file.Path, namedPath) || !severalFiles
            ? source.Path
            : Path.Combine(Path.GetDirectoryName(source.Path) ?? string.Empty, Path.GetFileName(file.Path));
        var (program, report) = await VerifyCommand.VerifyAsync(checkedProgram, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (program is null || report is null)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "explain", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        var (goals, matches) = await DeepWork.RunAsync(() =>
        {
            IReadOnlyList<ExplainGoal> all = ExplainView.Collect(checkedProgram, program, report);
            var selected = new List<Match>();
            foreach (ExplainGoal goal in all)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (subject.Line is int line
                    ? OnLine(goal, line, namedPath)
                    : goal.Id == subject.Id)
                {
                    selected.Add(new Match(goal, goal.Known(), program, Same(goal.File.Path, namedPath) ? null : source.Path));
                }
            }

            IReadOnlyList<ExplainGoal> inFile = [.. all.Where(goal => Same(goal.File.Path, checkedFile.Tree.File.Path))];
            return (inFile, selected);
        }, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> entries = [];
        bool differentEntries = false;
        if (subject.Line is not null || matches.Count == 0)
        {
            string folder = Path.GetDirectoryName(namedPath)!;
            IReadOnlyList<string> paths = await ExplainProgram.EntriesAsync(folder, Path.GetFileNameWithoutExtension(namedPath), cancellationToken).ConfigureAwait(false);
            entries = [.. paths.Select(path => Path.Combine(Path.GetDirectoryName(source.Path) ?? string.Empty, Path.GetFileName(path)))];
            var imported = new List<IReadOnlyList<Match>>();
            foreach (string entry in entries)
            {
                imported.Add(await ImporterMatchesAsync(entry, namedPath, subject, cancellationToken).ConfigureAwait(false));
            }

            if (subject.Line is not null)
            {
                foreach (Match match in imported.SelectMany(static group => group))
                {
                    if (match.Goal.Verdict != VerifyCommand.NoCallerWord)
                    {
                        matches.RemoveAll(prior => SameGoal(prior.Goal, match.Goal)
                            && prior.Goal.Verdict == VerifyCommand.NoCallerWord);
                    }

                    if (!matches.Any(prior => SameGoal(prior.Goal, match.Goal)
                        && (prior.Goal.Verdict == match.Goal.Verdict || match.Goal.Verdict == VerifyCommand.NoCallerWord)))
                    {
                        matches.Add(match);
                    }
                }
            }
            else if (imported.Count > 0)
            {
                IReadOnlyList<Match> first = imported[0];
                differentEntries = imported.Any(group => !group.Select(Key).SequenceEqual(first.Select(Key)));
                if (!differentEntries)
                {
                    matches.AddRange(first);
                }
            }
        }

        if (matches.Count == 0 && !differentEntries && subject.Id is { } emptyId
            && HasFunctionWithoutGoals(program, goals, namedPath, emptyId))
        {
            string message = $"'{emptyId}' has no goals in {source.Path}.";
            IReadOnlyList<ExplainedLabels> empty = ExplainLabels.Of([(program, emptyId)]);
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "explain", source.Path, "explained", ExitCodes.Success, diagnostics, [], writer =>
                {
                    writer.WriteString("message", message);
                    writer.WriteStartArray("goals");
                    writer.WriteEndArray();
                    ExplainLabels.Write(writer, empty);
                }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync((message + ExplainLabels.Text(empty)).AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Success;
        }

        if (matches.Count == 0)
        {
            int? near = subject.Line ?? ExplainView.DeclaredLineOfId(checkedFile.Tree, subject.Id!);
            string message = DiagnosticCodes.ExplainTargetNotFound.Code + ": Nothing to explain for '"
                + (subject.Line?.ToString(CultureInfo.InvariantCulture) ?? subject.Id) + "' in " + source.Path + ". " + Nearby(goals, near);
            if (subject.Id is { } id && entries.Count > 1)
            {
                message += " Give the file of the program you verified. Use "
                    + string.Join(" or ", entries.Select(entry => ShownPaths.Slashes(entry) + ":" + id)) + ".";
            }

            return await AgniCommandLine.ReportUsageAsync([message], json, output, error, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<ExplainedLabels> labels = ExplainLabels.Of(matches.Select(static match => (match.Program, match.Goal.Id)));
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "explain", source.Path, "explained", ExitCodes.Success, diagnostics, [], writer =>
            {
                writer.WriteStartArray("goals");
                foreach (var (goal, known, goalProgram, entry) in matches)
                {
                    writer.WriteStartObject();
                    if (severalFiles || entry is not null)
                    {
                        bool package = goalProgram.Modules?.Positions.Any(module => module.IsPackage && module.File == goal.File) == true;
                        writer.WriteString("file", ShownPaths.Slashes(package ? entry ?? source.Path : Shown(goal.File)));
                        if (package)
                        {
                            writer.WriteString("sourceFile", goal.File.Path);
                        }
                    }

                    if (entry is not null)
                    {
                        writer.WriteString("entryFile", ShownPaths.Slashes(entry));
                    }

                    writer.WriteString("id", goal.Id);
                    writer.WriteString("function", goal.ShownFunction);
                    writer.WriteString("kind", goal.Kind);
                    writer.WriteNumber("line", goal.Line);
                    writer.WriteNumber("column", goal.Column);
                    writer.WriteString("goal", goal.Goal);
                    writer.WriteStartArray("known");
                    foreach (string fact in known)
                    {
                        writer.WriteStringValue(fact);
                    }

                    writer.WriteEndArray();
                    writer.WriteString("verdict", goal.Verdict);
                    writer.WriteString("reason", goal.Reason);
                    VerifyCommand.WriteReasonCode(writer, goal.Reason);
                    VerifyCommand.WriteCounterexample(writer, goalProgram, goal.Counterexample);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                ExplainLabels.Write(writer, labels);
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            var text = new StringBuilder();
            foreach (var (goal, known, goalProgram, entry) in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (goalProgram.Modules?.Positions.Any(module => module.IsPackage && module.File == goal.File) == true)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{entry ?? source.Path}:{goal.Id}");
                    text.AppendLine(CultureInfo.InvariantCulture, $"  Location: {goal.File.Path}, line {goal.Line}, column {goal.Column}");
                }
                else
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{Shown(goal.File)}:{goal.Line}:{goal.Column} [{goal.Id}]");
                }
                text.AppendLine("  Goal: " + goal.Goal);
                if (entry is not null)
                {
                    text.AppendLine("  Verification entry: " + ShownPaths.Slashes(entry));
                }

                text.AppendLine("  Known: " + (known.Count == 0 ? "nothing yet" : string.Join("; ", known)));
                text.AppendLine("  Verdict: " + goal.Verdict);
                text.AppendLine("  Reason: " + goal.Reason);
                if (goal.Counterexample is { } broken)
                {
                    text.AppendLine("  Breaking input: " + VerifyCommand.Inputs(broken));
                    text.AppendLine("  " + broken.Stop);
                    if (broken.Note is { } note)
                    {
                        text.AppendLine("  " + note);
                    }
                }
            }

            text.Append(ExplainLabels.Text(labels).TrimStart('\n')).Append(labels.Count > 0 ? "\n" : string.Empty);
            await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<IReadOnlyList<Match>> ImporterMatchesAsync(
        string entry, string namedPath, ExplainSubject subject, CancellationToken cancellationToken)
    {
        CheckedProgram checkedProgram;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(entry, cancellationToken).ConfigureAwait(false);
            checkedProgram = await ProgramCommands.LoadAsync(entry, new SingleFileCommands.SourceInput(entry, bytes).Text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return [];
        }

        var (program, report) = await VerifyCommand.VerifyAsync(checkedProgram, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        if (program is null || report is null)
        {
            return [];
        }

        return await DeepWork.RunAsync<IReadOnlyList<Match>>(() =>
            [.. ExplainView.Collect(checkedProgram, program, report)
                .Where(goal => subject.Line is int line
                    ? OnLine(goal, line, namedPath)
                    : goal.Id == subject.Id && Same(goal.File.Path, namedPath))
                .Select(goal => new Match(goal, goal.Known(), program, entry))],
            cancellationToken).ConfigureAwait(false);
    }

    private static bool HasFunctionWithoutGoals(CoreProgram program, IReadOnlyList<ExplainGoal> goals, string path, string id)
    {
        string prefix = Path.GetFileNameWithoutExtension(path) + ".";
        string local = program.Modules is null && id.StartsWith(prefix, StringComparison.Ordinal) ? id[prefix.Length..] : id;
        return !goals.Any(goal => goal.Id == local)
            && (program.Functions.Concat(program.Lemmas).Any(function => VerifyCommand.StableId(program, function.Name) == local)
                || program.Tests.Any(test => VerifyCommand.StableId(program, "test \"" + test.Name + "\"") == local));
    }

    private static (int Line, int Column, string Kind, string Text) GoalKey(ExplainGoal goal) =>
        (goal.Line, goal.Column, goal.Kind, goal.GoalWithoutPlace);

    private static ((int Line, int Column, string Kind, string Text) Goal, string Verdict) Key(Match match) =>
        (GoalKey(match.Goal), match.Goal.Verdict);

    private static bool SameGoal(ExplainGoal first, ExplainGoal second) => GoalKey(first) == GoalKey(second);

    private static bool OnLine(ExplainGoal goal, int line, string path) =>
        goal.Line <= line && line <= goal.EndLine && Same(goal.File.Path, path);

    private static bool Same(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.Ordinal);

    private static string Nearby(IReadOnlyList<ExplainGoal> goals, int? line)
    {
        if (goals.Count == 0)
        {
            return "There are no goal ids in this file.";
        }

        var byLine = goals.GroupBy(static goal => goal.Line);
        IEnumerable<IGrouping<int, ExplainGoal>> nearby = byLine.Take(3);
        if (line is int target)
        {
            int distance = goals.Min(goal => Math.Abs(goal.Line - target));
            nearby = byLine.Where(group => Math.Abs(group.Key - target) == distance);
        }

        return (line is null ? "Goal ids on the first lines with goals: " : "Goal ids on the nearest lines: ")
            + string.Join("; ", nearby.Select(group => string.Create(CultureInfo.InvariantCulture, $"line {group.Key}: {string.Join(", ", group.Select(static goal => goal.Id).Distinct(StringComparer.Ordinal))}"))) + ".";
    }
}
