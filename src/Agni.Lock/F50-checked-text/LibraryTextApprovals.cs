using System.Text;
using System.Text.Json;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record BaselineLibraryText(string Package, string Written, bool Changes);

public static class LibraryTextApprovals
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(
        IReadOnlyList<CheckedFile> files, Func<string, string> approvalCommand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(approvalCommand);
        if (files.All(static file => file.CheckedTexts.Count == 0))
        {
            return [];
        }

        var diagnostics = new List<Diagnostic>();
        var waiting = new List<(SourceFile File, SheetLibraryText Command)>();
        HashSet<BaselineLibraryText> approved = await ApprovedAsync(files, cancellationToken).ConfigureAwait(false);
        foreach (CheckedFile file in files.Where(static file => file.CheckedTexts.Count > 0))
        {
            SourceFile source = file.Tree.File;
            IReadOnlyList<Diagnostic> unreadable = await UnreadableAsync(source, cancellationToken).ConfigureAwait(false);
            diagnostics.AddRange(unreadable);
            if (unreadable.Count == 0)
            {
                waiting.AddRange(LibraryTextSheet.Collect(file)
                    .Where(command => !approved.Contains(new BaselineLibraryText(command.Package, command.Written, command.Changes)))
                    .Select(command => (source, command)));
            }
        }

        foreach (var same in waiting.GroupBy(static item => (item.Command.Package, item.Command.Written, item.Command.Changes)))
        {
            (SourceFile source, SheetLibraryText first) = same.First();
            string functions = string.Join(", ", same.SelectMany(static item => item.Command.Functions).Distinct(StringComparer.Ordinal));
            ApprovalWords words = LibraryTextSheet.WordsOf(first.Package);
            string caution = LibraryTextSheet.Caution(first.Package, first.Written) is { } note ? " " + note : string.Empty;
            diagnostics.Add(new Diagnostic(DiagnosticCodes.DatabaseCommandNotApproved.Code, Severity.Error,
                $"This {words.Name} is new or changed, and no person has approved it. It {LibraryTextSheet.Does(first.Package, first.Changes)} and is used by {functions}. "
                + $"Ask a person to read it and then run {approvalCommand(source.Path)}. The {words.ShortName}: {LibraryTextSheet.Shown(first.Written)}{caution}",
                new SourceLocation(source, first.Span)));
        }

        return diagnostics;
    }

    public static async Task<ContractSheet> KeepUsedElsewhereAsync(ContractSheet sheet, Baseline? old, string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(sourcePath);
        List<BaselineLibraryText> gone = [.. (old?.LibraryTexts ?? [])
            .Where(before => !sheet.LibraryTexts.Any(now => now.Package == before.Package && now.Changes == before.Changes && string.Equals(now.Written, before.Written, StringComparison.Ordinal)))];
        if (gone.Count == 0)
        {
            return sheet;
        }

        string full = Path.GetFullPath(sourcePath);
        var kept = new List<SheetLibraryText>();
        foreach (string path in Directory.EnumerateFiles(Path.GetDirectoryName(full)!, "*.agni").Order(StringComparer.Ordinal))
        {
            if (string.Equals(path, full, StringComparison.Ordinal) || await TextAsync(path, cancellationToken).ConfigureAwait(false) is not { } text)
            {
                continue;
            }

            foreach (BaselineLibraryText command in gone.Where(command => text.Contains(command.Written, StringComparison.Ordinal)).ToArray())
            {
                gone.Remove(command);
                kept.Add(new SheetLibraryText(command.Package, command.Written, command.Changes, [], new TextSpan(0, 0)));
            }
        }

        return kept.Count == 0 ? sheet : sheet with { LibraryTexts = [.. sheet.LibraryTexts, .. kept] };
    }

    internal static bool IsField(string name) => ProjectLibrary.All.Any(library => library.Approval.Field == name);

    internal static IReadOnlyList<BaselineLibraryText> Read(JsonElement root, IReadOnlyList<string> unknown, List<string> problems)
    {
        if (unknown.Count == 0)
        {
            return [];
        }

        var texts = new List<BaselineLibraryText>();
        foreach (ProjectLibrary library in ProjectLibrary.All.Where(library => unknown.Contains(library.Approval.Field, StringComparer.Ordinal)))
        {
            Read(library, root.GetProperty(library.Approval.Field), texts, problems);
        }

        return texts;
    }

    private static void Read(ProjectLibrary library, JsonElement list, List<BaselineLibraryText> texts, List<string> problems)
    {
        ApprovalWords words = library.Approval;
        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"its \"{words.Field}\" is not a list");
            return;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (TextOf(item, "command") is not { Length: > 0 } written || LibraryTextSheet.ChangesIn(TextOf(item, "use")) is not { } changes)
            {
                problems.Add($"a {words.Name} in \"{words.Field}\" has no \"command\" and \"use\" (read or change)");
                continue;
            }

            var text = new BaselineLibraryText(library.Package, written, changes);
            if (texts.Contains(text))
            {
                problems.Add($"a {words.Name} is listed twice");
                continue;
            }

            texts.Add(text);
        }
    }

    internal static void Describe(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        IReadOnlyList<BaselineLibraryText> before = old?.LibraryTexts ?? [];
        var now = sheet.LibraryTexts.Select(static c => new BaselineLibraryText(c.Package, c.Written, c.Changes)).ToHashSet();
        lines.AddRange(sheet.LibraryTexts.Where(c => !before.Contains(new BaselineLibraryText(c.Package, c.Written, c.Changes)))
            .Select(static c => $"added {LibraryTextSheet.WordsOf(c.Package).Name} that {LibraryTextSheet.Does(c.Package, c.Changes)}, {c.UsedBy}: {LibraryTextSheet.Shown(c.Written)}"));
        lines.AddRange(before.Where(c => !now.Contains(c))
            .Select(static c => $"removed {LibraryTextSheet.WordsOf(c.Package).Name} that {LibraryTextSheet.Does(c.Package, c.Changes)}: {LibraryTextSheet.Shown(c.Written)}"));
    }

    private static async Task<HashSet<BaselineLibraryText>> ApprovedAsync(IReadOnlyList<CheckedFile> files, CancellationToken cancellationToken)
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

        var approved = new HashSet<BaselineLibraryText>();
        foreach (string path in paths.Where(ApprovalLock.BaselineMayExist))
        {
            if (await TextAsync(path, cancellationToken).ConfigureAwait(false) is { } text && Baseline.Read(text).Baseline is { } baseline)
            {
                approved.UnionWith(baseline.LibraryTexts);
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
