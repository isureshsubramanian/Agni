using System.Globalization;
using System.Text;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed record ExplainSubject(string Path, int? Line, string? Id);

internal static class ExplainCommand
{
    public const string Detail =
        "Use file.agni:12 to explain goals on line 12, or file.agni:total to explain goals with the id total from agni verify --json. "
        + "When the current folder contains exactly one .agni file, an id alone also works.";

    public static async Task<(ExplainSubject? Subject, string? Problem)> ParseSubjectAsync(IReadOnlyList<string> operands, CancellationToken cancellationToken)
    {
        string malformed = DiagnosticCodes.ExplainSubjectMalformed.Code + ": 'agni explain' takes one subject. " + Detail;
        if (operands.Count != 1 || string.IsNullOrWhiteSpace(operands[0]))
        {
            return (null, malformed);
        }

        string subject = operands[0];
        int separator = subject.LastIndexOf(".agni:", SingleFileCommands.ExtensionComparison);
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
        text.Length > 0 && !text.Any(char.IsControl)
        && ((text.StartsWith("test \"", StringComparison.Ordinal) && text.EndsWith('"'))
            || ((char.IsLetter(text[0]) || text[0] == '_')
                && !text.Any(char.IsWhiteSpace) && !text.Contains('/') && !text.Contains('\\')
                && (!text.Contains(':') || text.Contains(".fn@", StringComparison.Ordinal))));

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, ExplainSubject subject, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        CheckedProgram checkedProgram;
        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(source.Path)) ?? ".";
            IReadOnlyList<string> entries = await ExplainProgram.EntriesAsync(folder, Path.GetFileNameWithoutExtension(source.Path), cancellationToken).ConfigureAwait(false);
            if (entries.Count == 1)
            {
                byte[] bytes = await File.ReadAllBytesAsync(entries[0], cancellationToken).ConfigureAwait(false);
                checkedProgram = await ProgramCommands.LoadAsync(entries[0], new SingleFileCommands.SourceInput(entries[0], bytes).Text, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                checkedProgram = await ProgramCommands.LoadAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            string problem = exception.Message.StartsWith("AGNI", StringComparison.Ordinal)
                ? exception.Message
                : $"{DiagnosticCodes.ModuleFileMissing.Code}: {exception.Message}";
            return await AgniCommandLine.ReportUsageAsync([problem], json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string namedPath = Path.GetFullPath(source.Path);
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
            var selected = new List<(ExplainGoal Goal, IReadOnlyList<string> Known)>();
            foreach (ExplainGoal goal in all)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (subject.Line is int line
                    ? goal.Line <= line && line <= goal.EndLine && Same(goal.File.Path, checkedFile.Tree.File.Path)
                    : goal.Id == subject.Id)
                {
                    selected.Add((goal, goal.Known()));
                }
            }

            IReadOnlyList<ExplainGoal> inFile = [.. all.Where(goal => Same(goal.File.Path, checkedFile.Tree.File.Path))];
            return (inFile, selected);
        }, cancellationToken).ConfigureAwait(false);
        if (matches.Count == 0)
        {
            int? near = subject.Line ?? ExplainView.DeclaredLineOfId(checkedFile.Tree, subject.Id!);
            string message = DiagnosticCodes.ExplainTargetNotFound.Code + ": Nothing to explain for '"
                + (subject.Line?.ToString(CultureInfo.InvariantCulture) ?? subject.Id) + "' in " + source.Path + ". " + Nearby(goals, near);
            return await AgniCommandLine.ReportUsageAsync([message], json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "explain", source.Path, "explained", ExitCodes.Success, diagnostics, [], writer =>
            {
                writer.WriteStartArray("goals");
                foreach (var (goal, known) in matches)
                {
                    writer.WriteStartObject();
                    if (severalFiles)
                    {
                        writer.WriteString("file", ShownPaths.Source(Shown(goal.File)));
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
                    VerifyCommand.WriteCounterexample(writer, program, goal.Counterexample);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            var text = new StringBuilder();
            foreach (var (goal, known) in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                text.AppendLine(CultureInfo.InvariantCulture, $"{Shown(goal.File)}:{goal.Line}:{goal.Column} [{goal.Id}]");
                text.AppendLine("  Goal: " + goal.Goal);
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

            await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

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
