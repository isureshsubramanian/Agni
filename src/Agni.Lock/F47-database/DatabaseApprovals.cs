using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record BaselineDatabaseCommand(string Written, SqlUse Use);

public static class DatabaseApprovals
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(
        IReadOnlyList<CheckedFile> files, Func<string, string> approvalCommand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(approvalCommand);
        if (files.All(static file => file.DatabaseCommands.Count == 0))
        {
            return [];
        }

        var diagnostics = new List<Diagnostic>();
        var waiting = new List<(SourceFile File, SheetDatabaseCommand Command)>();
        HashSet<BaselineDatabaseCommand> approved = await ApprovedAsync(files, cancellationToken).ConfigureAwait(false);
        foreach (CheckedFile file in files.Where(static file => file.DatabaseCommands.Count > 0))
        {
            SourceFile source = file.Tree.File;
            IReadOnlyList<Diagnostic> unreadable = await UnreadableAsync(source, cancellationToken).ConfigureAwait(false);
            diagnostics.AddRange(unreadable);
            if (unreadable.Count == 0)
            {
                waiting.AddRange(DatabaseSheet.Commands(file)
                    .Where(command => !approved.Contains(new BaselineDatabaseCommand(command.Written, command.Use)))
                    .Select(command => (source, command)));
            }
        }

        foreach (var same in waiting.GroupBy(static item => (item.Command.Written, item.Command.Use)))
        {
            (SourceFile source, SheetDatabaseCommand first) = same.First();
            string functions = string.Join(", ", same.SelectMany(static item => item.Command.Functions).Distinct(StringComparer.Ordinal));
            string caution = DatabaseSheet.Caution(first.Written) is { } note ? " " + note : string.Empty;
            diagnostics.Add(new Diagnostic(DiagnosticCodes.DatabaseCommandNotApproved.Code, Severity.Error,
                $"This database command is new or changed, and no person has approved it. It {DatabaseSheet.Does(first.Use)} and is used by {functions}. "
                + $"Ask a person to read it and then run {approvalCommand(source.Path)}. The command: {DatabaseSheet.Shown(first.Written)}{caution}",
                new SourceLocation(source, first.Span)));
        }

        return diagnostics;
    }

    public static async Task<ContractSheet> KeepUsedElsewhereAsync(ContractSheet sheet, Baseline? old, string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(sourcePath);
        List<BaselineDatabaseCommand> gone = [.. (old?.DatabaseCommands ?? [])
            .Where(before => !sheet.DatabaseCommands.Any(now => now.Use == before.Use && string.Equals(now.Written, before.Written, StringComparison.Ordinal)))];
        if (gone.Count == 0)
        {
            return sheet;
        }

        string full = Path.GetFullPath(sourcePath);
        var kept = new List<SheetDatabaseCommand>();
        foreach (string path in Directory.EnumerateFiles(Path.GetDirectoryName(full)!, "*.agni").Order(StringComparer.Ordinal))
        {
            if (string.Equals(path, full, StringComparison.Ordinal) || await TextAsync(path, cancellationToken).ConfigureAwait(false) is not { } text)
            {
                continue;
            }

            foreach (BaselineDatabaseCommand command in gone.Where(command => text.Contains(command.Written, StringComparison.Ordinal)).ToArray())
            {
                gone.Remove(command);
                kept.Add(new SheetDatabaseCommand(command.Written, command.Use, [], new TextSpan(0, 0)));
            }
        }

        return kept.Count == 0 ? sheet : sheet with { DatabaseCommands = [.. sheet.DatabaseCommands, .. kept] };
    }

    internal static IReadOnlyList<BaselineDatabaseCommand> Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(DatabaseSheet.Field, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"its \"{DatabaseSheet.Field}\" is not a list");
            return [];
        }

        var commands = new List<BaselineDatabaseCommand>();
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (TextOf(item, "command") is not { Length: > 0 } written || DatabaseSheet.UseOf(TextOf(item, "use")) is not { } use)
            {
                problems.Add($"a database command in \"{DatabaseSheet.Field}\" has no \"command\" and \"use\" (read or change)");
                continue;
            }

            var command = new BaselineDatabaseCommand(written, use);
            if (commands.Contains(command))
            {
                problems.Add("a database command is listed twice");
                continue;
            }

            commands.Add(command);
        }

        return commands;
    }

    internal static void Describe(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        IReadOnlyList<BaselineDatabaseCommand> before = old?.DatabaseCommands ?? [];
        var now = sheet.DatabaseCommands.Select(static c => new BaselineDatabaseCommand(c.Written, c.Use)).ToHashSet();
        lines.AddRange(sheet.DatabaseCommands.Where(c => !before.Contains(new BaselineDatabaseCommand(c.Written, c.Use)))
            .Select(static c => $"added database command that {DatabaseSheet.Does(c.Use)}, {c.UsedBy}: {DatabaseSheet.Shown(c.Written)}"));
        lines.AddRange(before.Where(c => !now.Contains(c))
            .Select(static c => $"removed database command that {DatabaseSheet.Does(c.Use)}: {DatabaseSheet.Shown(c.Written)}"));
    }

    private static async Task<HashSet<BaselineDatabaseCommand>> ApprovedAsync(IReadOnlyList<CheckedFile> files, CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (string source in files.Select(static file => file.Tree.File.Path))
        {
            paths.UnionWith(Baseline.PathsFor(source).Select(Path.GetFullPath));
            if (Path.GetDirectoryName(Path.GetFullPath(source)) is { } folder && Directory.Exists(folder))
            {
                paths.UnionWith(Directory.EnumerateFiles(folder, "*" + Baseline.Extension));
            }
        }

        var approved = new HashSet<BaselineDatabaseCommand>();
        foreach (string path in paths.Where(ApprovalLock.BaselineMayExist))
        {
            if (await TextAsync(path, cancellationToken).ConfigureAwait(false) is { } text && Baseline.Read(text).Baseline is { } baseline)
            {
                approved.UnionWith(baseline.DatabaseCommands);
            }
        }

        return approved;
    }

    private static async Task<IReadOnlyList<Diagnostic>> UnreadableAsync(SourceFile source, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> paths = Baseline.PathsFor(source.Path);
        var problems = new List<Diagnostic>();
        foreach (string path in paths)
        {
            (_, _, Diagnostic? error) = await ApprovalLock.ReadAsync(source, path, ApprovalLock.BaselineName(path, paths.Count > 1), cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                problems.Add(error);
            }
        }

        return problems;
    }

    private static async Task<string?> TextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(path, StrictUtf8, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static string? TextOf(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
