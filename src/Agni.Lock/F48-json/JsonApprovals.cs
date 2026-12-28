using System.Text.Json;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record BaselineJsonType(string Name, IReadOnlyList<string> Names);

internal static class JsonApprovals
{
    private const string Advice = "Put the approved names back, or ask a person to approve the file again with contracts --approve.";

    public static void Compare(ContractSheet sheet, Baseline baseline, SourceFile file, List<Diagnostic> diagnostics)
    {
        foreach ((SheetJsonType? now, BaselineJsonType? before) in Matched(sheet, baseline))
        {
            if (before is not null && now is not { IsInJson: true } && (now is null || Changes(now, before) is null))
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.JsonNamesNotApproved.Code, Severity.Warning,
                    $"The approved JSON names of {JsonNameSheet.Shown([before.Name])} ({JsonNameSheet.Shown(before.Names)}) are not watched any more: the type is gone, is not pub any more, or is not used with JSON in this file any more. "
                    + "Put it back, or ask a person to approve the file again with contracts --approve.",
                    new SourceLocation(file, new TextSpan(0, 0))) { HasPosition = false });
            }
            else if (now is not null && before is null)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.JsonNamesNotApproved.Code, Severity.Warning,
                    $"The JSON names of {now.Name} ({now.Shown}) are not approved yet. Ask a person to approve the file with contracts --approve.",
                    new SourceLocation(file, now.Span)));
            }
            else if (now is not null && before is not null && Changes(now, before) is { } changes)
            {
                TextSpan span = now.Names.FirstOrDefault(name => !before.Names.Contains(name.Text, StringComparer.Ordinal))?.Span ?? now.Span;
                diagnostics.Add(new Diagnostic(DiagnosticCodes.JsonNamesNotApproved.Code, Severity.Warning,
                    $"The JSON names of {now.Name} changed since a person approved them: {changes}. Programs that send or read this JSON may stop working. {Advice}",
                    new SourceLocation(file, span)));
            }
        }
    }

    public static void Describe(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        foreach ((SheetJsonType? now, BaselineJsonType? before) in Matched(sheet, old))
        {
            if (now is not { IsInJson: true })
            {
                lines.Add($"removed JSON names of {JsonNameSheet.Shown([before!.Name])}: {JsonNameSheet.Shown(before.Names)}");
            }
            else if (before is null)
            {
                lines.Add($"added JSON names of {now.Name}: {now.Shown}");
            }
            else if (Changes(now, before) is { } changes)
            {
                lines.Add($"changed JSON names of {now.Name}: {changes}");
            }
        }
    }

    public static IReadOnlyList<BaselineJsonType> Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(JsonNameSheet.Field, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"its \"{JsonNameSheet.Field}\" is not a list");
            return [];
        }

        var types = new List<BaselineJsonType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String || name.GetString() is not { Length: > 0 } type
                || !item.TryGetProperty("names", out JsonElement names) || names.ValueKind != JsonValueKind.Array
                || names.EnumerateArray().Any(static n => n.ValueKind != JsonValueKind.String))
            {
                problems.Add($"an entry in \"{JsonNameSheet.Field}\" has no \"name\" and list of \"names\"");
                continue;
            }

            if (!seen.Add(type))
            {
                problems.Add($"the JSON names of {type} are listed twice");
                continue;
            }

            types.Add(new BaselineJsonType(type, [.. names.EnumerateArray().Select(static n => n.GetString()!)]));
        }

        return types;
    }

    private static IEnumerable<(SheetJsonType? Now, BaselineJsonType? Before)> Matched(ContractSheet sheet, Baseline? old)
    {
        var approved = (old?.JsonNames ?? []).ToDictionary(static t => t.Name, StringComparer.Ordinal);
        foreach (SheetJsonType now in sheet.JsonNames)
        {
            approved.Remove(now.Name, out BaselineJsonType? before);
            if (before is not null || now.IsInJson)
            {
                yield return (now, before);
            }
        }

        foreach (BaselineJsonType gone in approved.Values)
        {
            yield return (null, gone);
        }
    }

    private static string? Changes(SheetJsonType now, BaselineJsonType before)
    {
        string[] current = [.. now.Names.Select(static n => n.Text)];
        string[] gone = [.. before.Names.Except(current, StringComparer.Ordinal)];
        string[] added = [.. current.Except(before.Names, StringComparer.Ordinal)];
        string[] parts = [.. gone.Select(static n => n + " is gone"), .. added.Select(static n => n + " is new")];
        return parts.Length == 0 ? null : LibraryTextSheet.Shown(string.Join("; ", parts));
    }
}
