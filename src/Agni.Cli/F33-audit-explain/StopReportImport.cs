using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Lock;
using StopReport = Agni.Runtime.StopReport;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed record StopImport(string ReportPath, string Program, int Lines, int Matching, int Unreadable, IReadOnlyList<ReReviewFlag> NewFlags)
{
    public string Summary()
    {
        string read = $"Read {Count(Lines, "line")} of the stop report {ReportPath}: {Count(Matching, "stop")} of {Program}";
        string unreadable = Unreadable == 0 ? string.Empty : $", {Count(Unreadable, "line")} not a stop-report line and left out";
        string flagged = NewFlags.Count == 0
            ? "no promise newly flagged for re-review"
            : $"{Count(NewFlags.Count, "promise")} newly flagged for re-review";
        return read + unreadable + "; " + flagged + ".";
    }

    public void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject("stopReport");
        writer.WriteString("path", ReportPath);
        writer.WriteString("program", Program);
        writer.WriteNumber("lines", Lines);
        writer.WriteNumber("matching", Matching);
        writer.WriteNumber("unreadable", Unreadable);
        writer.WriteStartArray("newFlags");
        foreach (ReReviewFlag flag in NewFlags)
        {
            writer.WriteStartObject();
            FailureFeedback.WriteFields(writer, flag);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string Count(int count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");
}

internal static class StopReportImport
{
    public const string Option = "--stops";

    public static string? UsageProblem(string? reportPath)
    {
        if (reportPath is null)
        {
            return null;
        }

        if (Directory.Exists(reportPath))
        {
            return $"'{ShownPaths.Slashes(reportPath)}' is a folder, not a stop report. --stops takes the file that {StopReport.Variable} named when the program ran.";
        }

        return File.Exists(reportPath)
            ? null
            : $"The stop report '{ShownPaths.Slashes(reportPath)}' was not found. --stops takes the file that {StopReport.Variable} named when the program ran.";
    }

    public static async Task<(StopImport? Import, string? Problem)> ImportAsync(CheckedProgram checkedProgram, string reportPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkedProgram);
        ArgumentNullException.ThrowIfNull(reportPath);
        CheckedFile entryFile = checkedProgram.EntryFile;
        bool modules = checkedProgram.Files.Count > 1;
        CheckedFile host = checkedProgram.Files.Values.FirstOrDefault(file =>
            file.Main is not null && !ProofCode.IsProofFile(file.Tree.File.Path)) ?? entryFile;
        string program = CodeGenerator.ProgramNameFor(host.Tree.File.Path);
        var before = new Dictionary<string, IReadOnlyList<ReReviewFlag>>(StringComparer.Ordinal);
        if (checkedProgram.HasErrors)
        {
            return (null, $"The stop report cannot be imported while '{ShownPaths.Slashes(entryFile.Tree.File.Path)}' has source errors.");
        }

        foreach (CheckedFile file in checkedProgram.Files.Values)
        {
            string path = file.Tree.File.Path;
            before.Add(path, await CurrentFlagsAsync(path, cancellationToken).ConfigureAwait(false));
        }
        var newFlags = new List<ReReviewFlag>();
        int lines = 0, matching = 0, unreadable = 0;
        try
        {
            using var reader = new StreamReader(reportPath, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                lines++;
                (string Program, string Stop)? entry = Parse(line);
                if (entry is null)
                {
                    unreadable++;
                    continue;
                }

                if (!string.Equals(entry.Value.Program, program, StringComparison.Ordinal))
                {
                    continue;
                }

                matching++;
                foreach (CheckedFile file in checkedProgram.Files.Values)
                {
                    string path = file.Tree.File.Path;
                    ReReviewWriteResult recorded = await ReReviewFile.RecordStopAsync(path, entry.Value.Stop, modules ? file.ModuleName : null, cancellationToken).ConfigureAwait(false);
                    if (recorded.Problem is not null)
                    {
                        return (null, $"{DiagnosticCodes.BaselineUnreadable.Code}: {recorded.Problem}");
                    }

                    ReReviewFlag? flag = recorded.Flag;
                    if (flag is not null && !Importance.IsFlagged(before[path], flag))
                    {
                        newFlags.Add(flag with { File = path });
                        before[path] = [.. before[path], flag];
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"The stop report '{ShownPaths.Slashes(reportPath)}' could not be read: {exception.Message}");
        }

        return (new StopImport(reportPath, program, lines, matching, unreadable, newFlags), null);
    }

    private static (string Program, string Stop)? Parse(string line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(StopReport.ProgramProperty, out JsonElement program) || program.ValueKind != JsonValueKind.String
                || !root.TryGetProperty(StopReport.StopProperty, out JsonElement stop) || stop.ValueKind != JsonValueKind.String
                || !root.TryGetProperty(StopReport.TimeProperty, out JsonElement time) || time.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string? programName = program.GetString();
            string? stopText = stop.GetString();
            return string.IsNullOrEmpty(programName) || string.IsNullOrEmpty(stopText) || stopText.Contains('\n', StringComparison.Ordinal)
                ? null
                : (programName, stopText);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<ReReviewFlag>> CurrentFlagsAsync(string sourcePath, CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(sourcePath);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            (Baseline? baseline, _) = Baseline.Read(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            return baseline?.Flags ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
