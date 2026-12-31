using System.Text.Json;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record BaselineMayUse(string Name, bool IsPackage, IReadOnlyList<string> Words);

internal static class MayUseApprovals
{
    public static void Compare(ContractSheet sheet, Baseline baseline, SourceFile file, List<Diagnostic> diagnostics)
    {
        MayUseEntry[] added = [.. Added(sheet, baseline.MayUse)];
        if (added.Length == 0)
        {
            return;
        }

        diagnostics.Add(new Diagnostic(DiagnosticCodes.MayUseNotApproved.Code, Severity.Error,
            $"This program can use more than a person approved: {string.Join("; ", added.Select(static entry => entry.Title + ": " + MayUseSheet.Reading(entry)))}. "
            + "A person reviews this and approves the file again with contracts --approve.",
            new SourceLocation(file, new TextSpan(0, 0))) { HasPosition = false });
    }

    public static void Describe(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        if (sheet.MayUse is null)
        {
            return;
        }

        lines.AddRange(Added(sheet, old?.MayUse ?? []).Select(static entry => $"{entry.Title} may now use {MayUseSheet.Reading(entry)}"));
        foreach (BaselineMayUse before in old?.MayUse ?? [])
        {
            MayUseEntry? now = sheet.MayUse.FirstOrDefault(entry => Same(entry, before));
            string[] gone = [.. before.Words.Where(word => now?.Words.Any(item => item.Word == word) != true)];
            if (gone.Length > 0 && !IsOwn(sheet, before.Name, before.IsPackage))
            {
                lines.Add($"{before.Name} may no longer use {string.Join(", ", gone)}");
            }
        }
    }

    private static IEnumerable<MayUseEntry> Added(ContractSheet sheet, IReadOnlyList<BaselineMayUse> approved)
    {
        foreach (MayUseEntry entry in sheet.MayUse ?? [])
        {
            if (IsOwn(sheet, entry.Name, entry.IsPackage))
            {
                continue;
            }

            IReadOnlyList<string> before = approved.FirstOrDefault(item => Same(entry, item))?.Words ?? [];
            MayUseWord[] words = before.Contains(MayUseSheet.Anything, StringComparer.Ordinal) ? []
                : [.. entry.Words.Where(word => !before.Contains(word.Word, StringComparer.Ordinal))];
            if (words.Length > 0)
            {
                yield return entry with { Words = words };
            }
        }
    }

    private static bool IsOwn(ContractSheet sheet, string name, bool isPackage) =>
        !isPackage && string.Equals(name, Path.GetFileName(sheet.Path), StringComparison.Ordinal);

    private static bool Same(MayUseEntry entry, BaselineMayUse approved) =>
        entry.IsPackage == approved.IsPackage
        && string.Equals(entry.Name, approved.Name, entry.IsPackage ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static IReadOnlyList<BaselineMayUse> Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(MayUseSheet.Field, out JsonElement list))
        {
            return [];
        }

        var found = new List<BaselineMayUse>();
        foreach (JsonElement item in list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : (JsonElement[])[default])
        {
            bool isPackage = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("package", out _);
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty(isPackage ? "package" : "file", out JsonElement name) || name.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("words", out JsonElement words) || words.ValueKind != JsonValueKind.Array
                || words.EnumerateArray().Any(static word => word.ValueKind != JsonValueKind.Object
                    || !word.TryGetProperty("word", out JsonElement text) || text.ValueKind != JsonValueKind.String))
            {
                problems.Add($"its \"{MayUseSheet.Field}\" is not a list of files and packages with their \"words\"");
                return [];
            }

            found.Add(new BaselineMayUse(name.GetString()!, isPackage, [.. words.EnumerateArray().Select(static word => word.GetProperty("word").GetString()!)]));
        }

        return found;
    }
}
