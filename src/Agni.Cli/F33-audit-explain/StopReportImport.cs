using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Emit;
using Agni.Lock;
using Agni.Runtime;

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
            return $"'{reportPath}' is a folder, not a stop report. --stops takes the file that {StopReport.Variable} named when the program ran.";
        }

        return File.Exists(reportPath)
            ? null
            : $"The stop report '{reportPath}' was not found. --stops takes the file that {StopReport.Variable} named when the program ran.";
    }

    public static async Task<(StopImport? Import, string? Problem)> ImportAsync(string sourcePath, string reportPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(reportPath);
        string program = CodeGenerator.ProgramNameFor(Path.GetFileName(sourcePath));
        IReadOnlyList<ReReviewFlag> before = await CurrentFlagsAsync(sourcePath, cancellationToken).ConfigureAwait(false);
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
                ReReviewFlag? flag = await ReReviewFile.FlagStopAsync(sourcePath, entry.Value.Stop, cancellationToken).ConfigureAwait(false);
                if (flag is not null && !Importance.IsFlagged(before, flag) && !Importance.IsFlagged(newFlags, flag))
                {
                    newFlags.Add(flag);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"The stop report '{reportPath}' could not be read: {exception.Message}");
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
